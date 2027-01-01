using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace YuiPhysicalAI.Api
{
    // Relay published forecasts only. Resolution is local and never retains the user's message.
    public sealed class YuiJapanForecast
    {
        private const string BaseUrl = "https://www.jma.go.jp/bosai/forecast/";
        private static readonly TimeSpan Jst = TimeSpan.FromHours(9);
        private readonly string office;
        private readonly string[][] zones;
        private readonly int day;
        public string Area { get; }
        internal string CacheKey(DateTimeOffset now)
        {
            var local = now.ToOffset(Jst);
            // All three days share one public office bulletin. Re-evaluate
            // the zone, requested day and remaining rain windows on each use.
            return office + "|" + local.Date.Ticks + "|" + (local.Hour >= 17 ? 17 : local.Hour >= 11 ? 11 : local.Hour >= 5 ? 5 : 0);
        }
        public string Url { get; }

        internal YuiJapanForecast ForDay(string date) =>
            string.IsNullOrEmpty(date) ? this : new YuiJapanForecast(office, Area, new List<string[]>(zones), Offset(date));

        private static int Offset(string date) =>
            date == "明後日" || date == "あさって" ? 2 : date == "明日" || date == "あした" || date == "あす" ? 1 : 0;

        private YuiJapanForecast(string office, string area, List<string[]> zones, int day)
        {
            this.office = office;
            this.day = day;
            this.zones = zones.ToArray();
            Area = area;
            // 十勝・奄美 have distinct map areas but share a JSON feed with neighboring areas.
            var code = zones.Count == 1 ? zones[0][0] : office;
            Url = BaseUrl + "#area_type=offices&area_code=" + (code == "014030" || code == "460040" ? code : office);
        }

        public static bool TryResolve(string query, out YuiJapanForecast forecast)
        {
            forecast = null;
            if (string.IsNullOrWhiteSpace(query) || query.Length > 128) return false;
            string text = Regex.Replace(query, @"[\s、。！？!?,，]+", " ").Trim();
            if (!Regex.IsMatch(text, "天気|天候|降水確率|雨|雪|傘|晴れ|くもり|曇り")) return false;
            var dates = Regex.Matches(text, "明後日|あさって|明日|あした|あす|今日|本日|きょう|今夜|今晩");
            if (dates.Count > 1) return false;
            var date = dates.Count == 0 ? "" : dates[0].Value;
            int day = Offset(date);
            if (date.Length > 0) text = text.Replace(date, " ");

            // A single exact place must remain. Do not match 東京 inside 西東京 or 京都 inside 東京都.
            var parts = Regex.Split(text,
                @"\s+|天気予報|お?天気|天候|時間帯別|降水確率|雨|雪|傘|晴れる?|くもり|曇り|降る|降ります|必要|いる|要る|" +
                "教えて|調べて|ください|お願い(?:します)?|知りたい|何パーセント|どんな|どう|ですか|かな|ますか|の|って|は|で|を|と|が|も|か")
                .Where(s => s.Length > 0).ToArray();
            if (parts.Length != 1) return false;
            string place = parts[0];
            if (place == "沖縄") return false; // The prefecture spans four feeds; only 沖縄市 identifies that city.

            foreach (string row in Places)
            {
                var fields = row.Split(' ');
                string pref = fields[1], shortPref = pref.Substring(0, pref.Length - 1);
                bool all = (place == pref || place == shortPref) && place != "東京" && pref != "北海道" && pref != "沖縄県";
                string local = place.StartsWith(pref, StringComparison.Ordinal) ? place.Substring(pref.Length) : place;
                var selected = new List<string[]>();
                for (int i = 2; i < fields.Length; i++)
                {
                    var zone = fields[i].Split('|')[0].Split(':');
                    if (all || place == pref + zone[1] || (zone[1].EndsWith("地方", StringComparison.Ordinal) && place == zone[1]) ||
                        zone.Skip(2).Any(city => local == city || local + "市" == city || local + "区" == city || local + "町" == city))
                        selected.Add(zone);
                }
                if (selected.Count == 0) continue;
                string area = all ? pref : local + "（" + pref + " " + string.Join("・", selected.Select(z => z[1])) + "）";
                forecast = new YuiJapanForecast(fields[0], area, selected, day);
                return true;
            }
            return false;
        }

        // A location reply can omit the prefecture only when a full municipality
        // has exactly one zone in the nationwide table. The device path stays strict.
        internal static bool TryForMunicipality(string place, string day, out YuiJapanForecast forecast)
            => ResolveMunicipality(place, day, false, out forecast);

        public static bool TryForDevice(string place, string day, out YuiJapanForecast forecast)
            => ResolveMunicipality(place, day, true, out forecast);

        private static bool ResolveMunicipality(string place, string day, bool device, out YuiJapanForecast forecast)
        {
            forecast = null;
            if (string.IsNullOrWhiteSpace(place) || place.Length > 48) return false;
            int offset = Offset(day);
            foreach (var row in Places)
            {
                var fields = row.Split(' ');
                bool qualified = place.StartsWith(fields[1], StringComparison.Ordinal);
                if (!qualified && device) continue;
                var city = qualified ? place.Substring(fields[1].Length) : place;
                // Apple may supply the city alone or include its ward. Some
                // zones list the city, others (Kobe, Hiroshima) list wards.
                var parent = device ? Regex.Replace(city, @"^(.+市).+区$", "$1") : city;
                bool cityOnly = city.EndsWith("市", StringComparison.Ordinal);
                for (int i = 2; i < fields.Length; ++i)
                {
                    var pair = fields[i].Split('|');
                    if (pair.Length != 2 || !pair[1].Split(':').Any(name =>
                        name == city || name == parent || (cityOnly && name.StartsWith(city, StringComparison.Ordinal)
                        && name.EndsWith("区", StringComparison.Ordinal)))) continue;
                    if (forecast != null) { forecast = null; return false; }
                    var zone = pair[0].Split(':');
                    string label = device ? "この地域の予報" : place;
                    forecast = new YuiJapanForecast(fields[0], label + "（" + zone[1] + "）",
                        new List<string[]> { zone }, offset);
                }
            }
            return forecast != null;
        }

        private static class Transport
        {
            internal static readonly HttpClient Client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
                { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 128 * 1024 };
        }

        public async Task<string> FetchAsync(CancellationToken token)
        {
            var body = await FetchBulletinAsync(token).ConfigureAwait(false);
            return body == null ? "天気予報を取得できませんでした。" : Format(body, DateTimeOffset.UtcNow);
        }

        internal async Task<string> FetchBulletinAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var response = await Transport.Client.GetAsync(BaseUrl + "data/forecast/" + office + ".json", token).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                return body;
            }
            catch (Exception e) when (e is HttpRequestException || e is IOException || e is OperationCanceledException || e is NotSupportedException)
            {
                token.ThrowIfCancellationRequested();
                return null;
            }
        }

        private static bool Time(JToken value, out DateTimeOffset time) =>
            DateTimeOffset.TryParseExact((string)value, "yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out time) && time.Offset == Jst;

        internal string Format(string json, DateTimeOffset now)
        {
            now = now.ToOffset(Jst);
            var target = now.Date.AddDays(day);
            string heading = Area.Split('（')[0] + "　" + target.ToString("M月d日", CultureInfo.InvariantCulture) +
                (day == 0 ? "（今日）" : day == 1 ? "（明日）" : "（明後日）");
            string unknown = heading + "の予報は未確認です。";
            try
            {
                // Only the short-range bulletin. Weekly probability is daily, not six-hourly.
                var data = JsonConvert.DeserializeObject<JArray>(json, new JsonSerializerSettings { DateParseHandling = DateParseHandling.None, MaxDepth = 16 });
                if (data == null || data.Count == 0 || !(data[0]?["timeSeries"] is JArray series) ||
                    !Time(data[0]["reportDatetime"], out var issued)) return unknown;
                var latest = now.Date.AddHours(now.Hour >= 17 ? 17 : now.Hour >= 11 ? 11 : now.Hour >= 5 ? 5 : -7);
                if (issued > now || issued.DateTime < latest) return unknown;
                var output = new StringBuilder(heading);
                foreach (var zone in zones)
                {
                    string weather = null;
                    var chances = new SortedDictionary<int, string>();
                    foreach (var group in series.OfType<JObject>())
                    {
                        if (!(group["areas"] is JArray rows) || !(group["timeDefines"] is JArray times)) continue;
                        foreach (var row in rows.OfType<JObject>())
                        {
                            if ((string)row["area"]?["code"] != zone[0] || (string)row["area"]?["name"] != zone[1]) continue;
                            for (int i = 0; i < times.Count; i++)
                            {
                                if (!Time(times[i], out var stamp) || stamp.Date != target) continue;
                                if (row["weathers"] is JArray conditions && conditions.Count == times.Count && conditions[i].Type == JTokenType.String)
                                {
                                    var description = ((string)conditions[i]).Trim();
                                    if (weather != null || !Regex.IsMatch(description, @"^[一-龯ぁ-んァ-ヺー々０-９0-9、。・（）　 ]{1,250}$")) return unknown;
                                    weather = (stamp.TimeOfDay == TimeSpan.Zero ? "" :
                                        stamp.ToString(stamp.Minute == 0 ? "H時" : "H時mm分", CultureInfo.InvariantCulture) + "以降 ") + description;
                                }
                                if (row["weatherCodes"] == null && row["reliabilities"] == null && row["pops"] is JArray pops &&
                                    pops.Count == times.Count && stamp.Hour % 6 == 0 && stamp.Minute == 0 &&
                                    stamp.AddHours(6) > now && pops[i].Type == JTokenType.String &&
                                    int.TryParse((string)pops[i], NumberStyles.None, CultureInfo.InvariantCulture, out var pop) && pop >= 0 && pop <= 100)
                                {
                                    if (chances.ContainsKey(stamp.Hour)) return unknown;
                                    chances[stamp.Hour] = pop + "%";
                                }
                            }
                        }
                    }
                    if (chances.Count > 0)
                        for (int h = 0; h < 24; h += 6)
                            if (!chances.ContainsKey(h) && target.AddHours(h) >= issued.DateTime &&
                                target.AddHours(h + 6) > now.DateTime) chances[h] = "未確認";
                    output.AppendLine();
                    if (zones.Length > 1 || !Area.Contains(zone[1])) output.Append(zone[1]).Append("　");
                    output.Append(weather ?? "天気未確認").AppendLine();
                    // Preserve gaps and individual periods. Four equal windows cover the full day.
                    output.Append("降水確率　").Append(chances.Count == 0 ? "未確認" :
                        chances.Count == 4 && chances.Values.Distinct().Count() == 1 ? chances.Values.First() :
                        string.Join("、", chances.Select(p => $"{p.Key}〜{p.Key + 6}時 {p.Value}")));
                }
                return output.ToString();
            }
            catch (Exception e) when (e is JsonException || e is ArgumentException || e is InvalidOperationException || e is FormatException)
            {
                return unknown;
            }
        }

        // Older saved forecasts also contain ideographic spaces inside the weather text.
        // Only treat an actual forecast-zone name as a prefix.
        private static readonly Lazy<HashSet<string>> ZoneNames = new Lazy<HashSet<string>>(() =>
            new HashSet<string>(Places.SelectMany(row => row.Split(' ').Skip(2))
                .Select(field => field.Split('|')[0].Split(':')[1]), StringComparer.Ordinal));
        internal static bool IsZoneName(string label) => ZoneNames.Value.Contains(label);

        // Source: JMA area.json, selected and grouped by Yui. Office, prefecture, zone code:name:aliases|device municipalities (2027-01-01).
        // https://www.jma.go.jp/bosai/common/const/area.json
        private static readonly string[] Places =
        {
            "011000 北海道 011000:宗谷地方:稚内市|中頓別町:利尻富士町:利尻町:幌延町:枝幸町:浜頓別町:猿払村:礼文町:稚内市:豊富町",
            "012000 北海道 012010:上川地方:旭川市|上富良野町:上川町:下川町:中富良野町:中川町:剣淵町:南富良野町:占冠村:名寄市:和寒町:士別市:富良野市:幌加内町:当麻町:愛別町:旭川市:東川町:東神楽町:比布町:美深町:美瑛町:音威子府村:鷹栖町 012020:留萌地方|初山別村:増毛町:天塩町:小平町:留萌市:羽幌町:苫前町:遠別町",
            "013000 北海道 013010:網走地方:網走市|佐呂間町:北見市:大空町:小清水町:斜里町:津別町:清里町:網走市:美幌町 013020:北見地方|北見市:置戸町:訓子府町 013030:紋別地方|湧別町:滝上町:紋別市:興部町:西興部村:遠軽町:雄武町",
            "014100 北海道 014010:根室地方:根室市|中標津町:別海町:根室市:標津町:羅臼町 014020:釧路地方:釧路市|厚岸町:弟子屈町:標茶町:浜中町:白糠町:釧路市:釧路町:鶴居村 014030:十勝地方:帯広市|上士幌町:中札内村:士幌町:大樹町:帯広市:幕別町:広尾町:新得町:更別村:本別町:池田町:浦幌町:清水町:芽室町:豊頃町:足寄町:陸別町:音更町:鹿追町",
            "015000 北海道 015010:胆振地方:室蘭市:苫小牧市|むかわ町:伊達市:厚真町:壮瞥町:安平町:室蘭市:洞爺湖町:登別市:白老町:苫小牧市:豊浦町 015020:日高地方|えりも町:平取町:新ひだか町:新冠町:日高町:様似町:浦河町",
            "016000 北海道 016010:石狩地方:千歳市:札幌市|北広島市:千歳市:当別町:恵庭市:新篠津村:札幌市:江別市:石狩市 016020:空知地方|三笠市:上砂川町:北竜町:南幌町:夕張市:奈井江町:妹背牛町:岩見沢市:新十津川町:月形町:栗山町:歌志内市:沼田町:浦臼町:深川市:滝川市:由仁町:砂川市:秩父別町:美唄市:芦別市:赤平市:長沼町:雨竜町 016030:後志地方:小樽市|ニセコ町:京極町:仁木町:余市町:倶知安町:共和町:古平町:喜茂別町:寿都町:小樽市:岩内町:島牧村:泊村:留寿都村:真狩村:神恵内村:積丹町:蘭越町:赤井川村:黒松内町",
            "017000 北海道 017010:渡島地方:函館市|七飯町:八雲町:函館市:北斗市:木古内町:松前町:森町:知内町:福島町:長万部町:鹿部町 017020:檜山地方|せたな町:上ノ国町:乙部町:今金町:八雲町:厚沢部町:奥尻町:江差町",
            "020000 青森県 020010:津軽:弘前市:青森市|つがる市:中泊町:五所川原市:今別町:外ヶ浜町:大鰐町:平内町:平川市:弘前市:板柳町:深浦町:田舎館村:蓬田村:藤崎町:西目屋村:青森市:鰺ヶ沢町:鶴田町:黒石市 020020:下北|むつ市:佐井村:大間町:東通村:風間浦村 020030:三八上北:八戸市|おいらせ町:七戸町:三戸町:三沢市:五戸町:八戸市:六ヶ所村:六戸町:十和田市:南部町:新郷村:東北町:横浜町:田子町:野辺地町:階上町",
            "030000 岩手県 030010:内陸:盛岡市|一戸町:一関市:九戸村:二戸市:八幡平市:北上市:奥州市:岩手町:平泉町:滝沢市:盛岡市:矢巾町:紫波町:花巻市:葛巻町:西和賀町:軽米町:遠野市:金ケ崎町:雫石町 030020:沿岸北部|久慈市:宮古市:山田町:岩泉町:普代村:洋野町:田野畑村:野田村 030030:沿岸南部|住田町:大槌町:大船渡市:釜石市:陸前高田市",
            "040000 宮城県 040010:東部:仙台市:石巻市|七ヶ浜町:丸森町:亘理町:仙台市:利府町:南三陸町:名取市:塩竈市:多賀城市:大和町:大崎市:大河原町:大郷町:女川町:富谷市:山元町:岩沼市:村田町:東松島市:松島町:柴田町:栗原市:気仙沼市:涌谷町:登米市:石巻市:美里町:角田市 040020:西部:仙台市|七ヶ宿町:仙台市:加美町:大和町:大崎市:大衡村:川崎町:栗原市:白石市:色麻町:蔵王町",
            "050000 秋田県 050010:沿岸:秋田市|にかほ市:三種町:五城目町:井川町:八峰町:八郎潟町:大潟村:潟上市:由利本荘市:男鹿市:秋田市:能代市:藤里町 050020:内陸|上小阿仁村:仙北市:北秋田市:大仙市:大館市:小坂町:東成瀬村:横手市:湯沢市:美郷町:羽後町:鹿角市",
            "060000 山形県 060010:村山:山形市|上山市:中山町:大江町:大石田町:天童市:寒河江市:尾花沢市:山形市:山辺町:朝日町:村山市:東根市:河北町:西川町 060020:置賜|南陽市:小国町:川西町:白鷹町:米沢市:長井市:飯豊町:高畠町 060030:庄内:酒田市|三川町:庄内町:遊佐町:酒田市:鶴岡市 060040:最上|大蔵村:戸沢村:新庄市:最上町:真室川町:舟形町:金山町:鮭川村",
            "070000 福島県 070010:中通り:福島市:郡山市|三春町:中島村:二本松市:伊達市:古殿町:国見町:塙町:大玉村:天栄村:小野町:川俣町:平田村:本宮市:桑折町:棚倉町:泉崎村:浅川町:玉川村:田村市:白河市:矢吹町:矢祭町:石川町:福島市:西郷村:郡山市:鏡石町:須賀川市:鮫川村 070020:浜通り:いわき市|いわき市:南相馬市:双葉町:大熊町:富岡町:川内村:広野町:新地町:楢葉町:浪江町:相馬市:葛尾村:飯舘村 070030:会津:会津若松市:郡山市|三島町:下郷町:会津坂下町:会津美里町:会津若松市:北塩原村:南会津町:只見町:喜多方市:天栄村:昭和村:柳津町:檜枝岐村:湯川村:猪苗代町:磐梯町:西会津町:郡山市:金山町",
            "080000 茨城県 080010:北部:水戸市|ひたちなか市:北茨城市:城里町:大子町:大洗町:小美玉市:常陸大宮市:常陸太田市:日立市:東海村:水戸市:笠間市:茨城町:那珂市:高萩市 080020:南部:つくば市|かすみがうら市:つくばみらい市:つくば市:下妻市:五霞町:八千代町:利根町:取手市:古河市:土浦市:坂東市:境町:守谷市:常総市:桜川市:河内町:潮来市:牛久市:石岡市:神栖市:稲敷市:筑西市:結城市:美浦村:行方市:鉾田市:阿見町:鹿嶋市:龍ケ崎市",
            "090000 栃木県 090010:南部:宇都宮市|さくら市:上三川町:下野市:佐野市:壬生町:宇都宮市:小山市:市貝町:栃木市:益子町:真岡市:芳賀町:茂木町:足利市:那珂川町:那須烏山市:野木町:高根沢町:鹿沼市 090020:北部:日光市|塩谷町:大田原市:日光市:日光市今市:矢板市:那須塩原市:那須町",
            "100000 群馬県 100010:南部:前橋市:高崎市|みどり市:上野村:下仁田町:伊勢崎市:前橋市:千代田町:南牧村:吉岡町:大泉町:太田市:安中市:富岡市:明和町:板倉町:桐生市:榛東村:渋川市:玉村町:甘楽町:神流町:藤岡市:邑楽町:館林市:高崎市 100020:北部|みなかみ町:中之条町:嬬恋村:川場村:昭和村:東吾妻町:沼田市:片品村:草津町:長野原町:高山村",
            "110000 埼玉県 110010:南部:さいたま市:川口市:川越市:所沢市|さいたま市:ふじみ野市:三芳町:三郷市:上尾市:伊奈町:入間市:八潮市:北本市:吉川市:和光市:坂戸市:宮代町:富士見市:川口市:川島町:川越市:幸手市:志木市:戸田市:所沢市:新座市:日高市:春日部市:朝霞市:杉戸町:松伏町:桶川市:毛呂山町:狭山市:白岡市:草加市:蓮田市:蕨市:越生町:越谷市:飯能市:鶴ヶ島市 110020:北部:熊谷市|ときがわ町:上里町:久喜市:加須市:吉見町:寄居町:小川町:嵐山町:本庄市:東松山市:東秩父村:深谷市:滑川町:熊谷市:神川町:美里町:羽生市:行田市:鳩山町:鴻巣市 110030:秩父地方:秩父市|小鹿野町:横瀬町:皆野町:秩父市:長瀞町",
            "120000 千葉県 120010:北西部:千葉市:成田市:松戸市:柏市:浦安市:船橋市|佐倉市:八千代市:八街市:千葉市:印西市:四街道市:富里市:市原市:市川市:成田市:我孫子市:松戸市:柏市:栄町:流山市:浦安市:白井市:習志野市:船橋市:酒々井町:野田市:鎌ケ谷市 120020:北東部:銚子市|一宮町:九十九里町:匝瑳市:多古町:大網白里市:山武市:旭市:東庄町:東金市:横芝光町:白子町:睦沢町:神崎町:芝山町:茂原市:銚子市:長南町:長柄町:長生村:香取市 120030:南部|いすみ市:勝浦市:南房総市:君津市:大多喜町:富津市:御宿町:木更津市:袖ケ浦市:鋸南町:館山市:鴨川市",
            "130000 東京都 130010:東京地方:三鷹市:世田谷区:八王子市:千代田区:台東区:品川区:大田区:新宿区:東村山市:武蔵野市:渋谷区:町田市:目黒区:立川市:練馬区:豊島区:東京:東京23区:23区|あきる野市:三鷹市:世田谷区:中央区:中野区:八王子市:北区:千代田区:台東区:品川区:国分寺市:国立市:墨田区:多摩市:大田区:奥多摩町:小平市:小金井市:府中市:文京区:新宿区:日の出町:日野市:昭島市:杉並区:東久留米市:東大和市:東村山市:板橋区:檜原村:武蔵村山市:武蔵野市:江戸川区:江東区:清瀬市:渋谷区:港区:狛江市:瑞穂町:町田市:目黒区:福生市:稲城市:立川市:練馬区:羽村市:荒川区:葛飾区:西東京市:調布市:豊島区:足立区:青梅市 130020:伊豆諸島北部|利島村:大島町:新島村:神津島村 130030:伊豆諸島南部:八丈町:八丈島|三宅村:八丈町:御蔵島村:青ヶ島村 130040:小笠原諸島:小笠原村|小笠原村",
            "140000 神奈川県 140010:東部:川崎市:横浜市:横須賀市:藤沢市:鎌倉市|三浦市:二宮町:大和市:大磯町:寒川町:川崎市:平塚市:座間市:横浜市:横須賀市:海老名市:綾瀬市:茅ヶ崎市:葉山町:藤沢市:逗子市:鎌倉市 140020:西部:小田原市:相模原市:箱根町|中井町:伊勢原市:南足柄市:厚木市:大井町:小田原市:山北町:愛川町:松田町:清川村:湯河原町:相模原市:真鶴町:秦野市:箱根町:開成町",
            "150000 新潟県 150010:下越:新潟市|五泉市:弥彦村:新潟市:新発田市:村上市:燕市:粟島浦村:聖籠町:胎内市:関川村:阿賀町:阿賀野市 150020:中越:長岡市|三条市:出雲崎町:刈羽村:加茂市:十日町市:南魚沼市:小千谷市:柏崎市:津南町:湯沢町:田上町:見附市:長岡市:魚沼市 150030:上越:上越市|上越市:妙高市:糸魚川市 150040:佐渡:佐渡市|佐渡市",
            "160000 富山県 160010:東部:富山市|上市町:入善町:富山市:朝日町:滑川市:立山町:舟橋村:魚津市:黒部市 160020:西部|南砺市:射水市:小矢部市:氷見市:砺波市:高岡市",
            "170000 石川県 170010:加賀:金沢市|かほく市:内灘町:加賀市:小松市:川北町:津幡町:白山市:能美市:野々市市:金沢市 170020:能登:輪島市|七尾市:中能登町:宝達志水町:志賀町:珠洲市:穴水町:羽咋市:能登町:輪島市",
            "180000 福井県 180010:嶺北:福井市|あわら市:勝山市:南越前町:坂井市:大野市:永平寺町:池田町:福井市:越前市:越前町:鯖江市 180020:嶺南|おおい町:小浜市:敦賀市:美浜町:若狭町:高浜町",
            "190000 山梨県 190010:中・西部:甲府市|中央市:北杜市:南アルプス市:南部町:富士川町:山梨市:市川三郷町:早川町:昭和町:甲州市:甲府市:甲斐市:笛吹市:身延町:韮崎市 190020:東部・富士五湖:富士吉田市|上野原市:丹波山村:大月市:富士吉田市:富士河口湖町:小菅村:山中湖村:忍野村:西桂町:道志村:都留市:鳴沢村",
            "200000 長野県 200010:北部:長野市|中野市:信濃町:千曲市:坂城町:大町市:小川村:小布施町:小谷村:山ノ内町:木島平村:松川村:栄村:池田町:白馬村:野沢温泉村:長野市:須坂市:飯山市:飯綱町:高山村 200020:中部:松本市:軽井沢町|上田市:下諏訪町:佐久市:佐久穂町:北相木村:南牧村:南相木村:原村:塩尻市:安曇野市:富士見町:小海町:小諸市:山形村:岡谷市:川上村:御代田町:朝日村:東御市:松本市:生坂村:立科町:筑北村:茅野市:諏訪市:軽井沢町:長和町:青木村:麻績村 200030:南部|上松町:下條村:中川村:伊那市:南木曽町:南箕輪村:喬木村:塩尻市:売木村:大桑村:大鹿村:天龍村:宮田村:平谷村:木曽町:木祖村:松川町:根羽村:泰阜村:王滝村:箕輪町:豊丘村:辰野町:阿南町:阿智村:飯島町:飯田市:駒ヶ根市:高森町",
            "210000 岐阜県 210010:美濃地方:岐阜市|七宗町:中津川市:八百津町:北方町:可児市:各務原市:土岐市:坂祝町:垂井町:多治見市:大垣市:大野町:安八町:富加町:山県市:岐南町:岐阜市:川辺町:御嵩町:恵那市:揖斐川町:本巣市:東白川村:池田町:海津市:瑞浪市:瑞穂市:白川町:神戸町:笠松町:美濃加茂市:美濃市:羽島市:輪之内町:郡上市:関ケ原町:関市:養老町 210020:飛騨地方:高山市|下呂市:白川村:飛騨市:高山市",
            "220000 静岡県 220010:中部:静岡市|吉田町:島田市:川根本町:焼津市:牧之原市:藤枝市:静岡市 220020:伊豆:熱海市|下田市:伊東市:伊豆の国市:伊豆市:函南町:南伊豆町:東伊豆町:松崎町:河津町:熱海市:西伊豆町 220030:東部:富士市:沼津市|三島市:富士宮市:富士市:小山町:御殿場市:沼津市:清水町:裾野市:長泉町 220040:西部:浜松市|御前崎市:掛川市:森町:浜松市:湖西市:磐田市:菊川市:袋井市",
            "230000 愛知県 230010:西部:名古屋市:岡崎市:豊田市|あま市:みよし市:一宮市:刈谷市:北名古屋市:半田市:南知多町:名古屋市:大口町:大府市:大治町:安城市:小牧市:尾張旭市:岡崎市:岩倉市:常滑市:幸田町:弥富市:愛西市:扶桑町:日進市:春日井市:東浦町:東海市:東郷町:武豊町:江南市:津島市:清須市:瀬戸市:犬山市:知多市:知立市:碧南市:稲沢市:美浜町:蟹江町:西尾市:豊山町:豊明市:豊田市:長久手市:阿久比町:飛島村:高浜市 230020:東部:豊橋市:豊田市|新城市:東栄町:田原市:蒲郡市:設楽町:豊川市:豊根村:豊橋市:豊田市",
            "240000 三重県 240010:北中部:四日市市:津市|いなべ市:亀山市:伊賀市:名張市:四日市市:多気町:川越町:明和町:朝日町:木曽岬町:東員町:松阪市:桑名市:津市:菰野町:鈴鹿市 240020:南部:伊勢市|伊勢市:南伊勢町:大台町:大紀町:尾鷲市:度会町:御浜町:志摩市:熊野市:玉城町:紀北町:紀宝町:鳥羽市",
            "250000 滋賀県 250010:南部:大津市|大津市:守山市:日野町:東近江市:栗東市:湖南市:甲賀市:竜王町:草津市:近江八幡市:野洲市 250020:北部:大津市:彦根市|多賀町:大津市:彦根市:愛荘町:甲良町:米原市:豊郷町:長浜市:高島市",
            "260000 京都府 260010:南部:京都市|久御山町:亀岡市:井手町:京丹波町:京田辺市:京都市:八幡市:南丹市:南山城村:向日市:和束町:城陽市:大山崎町:宇治市:宇治田原町:木津川市:笠置町:精華町:長岡京市 260020:北部:舞鶴市|与謝野町:京丹後市:伊根町:宮津市:福知山市:綾部市:舞鶴市",
            "270000 大阪府 270000:大阪府:吹田市:堺市:大阪市:東大阪市:豊中市|交野市:八尾市:千早赤阪村:吹田市:和泉市:四條畷市:堺市:大東市:大阪市:大阪狭山市:太子町:守口市:富田林市:寝屋川市:岬町:岸和田市:島本町:忠岡町:摂津市:東大阪市:松原市:枚方市:柏原市:池田市:河内長野市:河南町:泉佐野市:泉南市:泉大津市:熊取町:田尻町:箕面市:羽曳野市:能勢町:茨木市:藤井寺市:豊中市:豊能町:貝塚市:門真市:阪南市:高槻市:高石市",
            "280000 兵庫県 280010:南部:姫路市:尼崎市:神戸市:西宮市|たつの市:三木市:三田市:上郡町:丹波市:丹波篠山市:伊丹市:佐用町:加古川市:加東市:加西市:南あわじ市:多可町:太子町:姫路市:宍粟市:宝塚市:小野市:尼崎市:川西市:市川町:播磨町:明石市:洲本市:淡路市:猪名川町:相生市:神戸市中央区:神戸市兵庫区:神戸市北区:神戸市垂水区:神戸市東灘区:神戸市灘区:神戸市西区:神戸市長田区:神戸市須磨区:神河町:福崎町:稲美町:芦屋市:西宮市:西脇市:赤穂市:高砂市 280020:北部|新温泉町:朝来市:豊岡市:養父市:香美町",
            "290000 奈良県 290010:北部:奈良市|三宅町:三郷町:上牧町:下市町:五條市:吉野町:大和郡山市:大和高田市:大淀町:天理市:奈良市:宇陀市:安堵町:山添村:川西町:平群町:広陵町:御所市:斑鳩町:明日香村:桜井市:橿原市:河合町:王寺町:生駒市:田原本町:葛城市:香芝市:高取町 290020:南部|上北山村:下北山村:五條市:十津川村:天川村:川上村:御杖村:曽爾村:東吉野村:野迫川村:黒滝村",
            "300000 和歌山県 300010:北部:和歌山市|かつらぎ町:みなべ町:九度山町:印南町:和歌山市:岩出市:広川町:御坊市:日高川町:日高町:有田川町:有田市:橋本市:海南市:湯浅町:由良町:紀の川市:紀美野町:美浜町:高野町 300020:南部|すさみ町:上富田町:串本町:北山村:古座川町:太地町:新宮市:田辺市:白浜町:那智勝浦町",
            "310000 鳥取県 310010:東部:鳥取市|八頭町:岩美町:智頭町:若桜町:鳥取市 310020:中・西部:米子市|三朝町:伯耆町:倉吉市:北栄町:南部町:境港市:大山町:日南町:日吉津村:日野町:江府町:湯梨浜町:琴浦町:米子市",
            "320000 島根県 320010:東部:出雲市:松江市|出雲市:奥出雲町:安来市:松江市:雲南市:飯南町 320020:西部|吉賀町:大田市:川本町:江津市:津和野町:浜田市:益田市:美郷町:邑南町 320030:隠岐|海士町:知夫村:西ノ島町:隠岐の島町",
            "330000 岡山県 330010:南部:倉敷市:岡山市|井原市:倉敷市:備前市:吉備中央町:和気町:岡山市:早島町:浅口市:瀬戸内市:玉野市:矢掛町:笠岡市:総社市:赤磐市:里庄町:高梁市 330020:北部|久米南町:勝央町:奈義町:新庄村:新見市:津山市:真庭市:美作市:美咲町:西粟倉村:鏡野町",
            "340000 広島県 340010:南部:尾道市:広島市:福山市|三原市:世羅町:呉市:坂町:大崎上島町:大竹市:尾道市:広島市中区:広島市佐伯区:広島市南区:広島市安佐北区:広島市安佐南区:広島市安芸区:広島市東区:広島市西区:府中市:府中町:廿日市市:東広島市:江田島市:海田町:熊野町:神石高原町:福山市:竹原市 340020:北部|三次市:北広島町:安芸太田町:安芸高田市:庄原市",
            "350000 山口県 350010:西部:下関市|下関市:宇部市:山陽小野田市 350020:中部:山口市|下松市:周南市:山口市:防府市 350030:東部|上関町:光市:周防大島町:和木町:岩国市:平生町:柳井市:田布施町 350040:北部|美祢市:萩市:長門市:阿武町",
            "360000 徳島県 360010:北部:徳島市|つるぎ町:三好市:上板町:佐那河内村:北島町:吉野川市:小松島市:徳島市:東みよし町:松茂町:板野町:石井町:神山町:美馬市:藍住町:阿波市:鳴門市 360020:南部|上勝町:勝浦町:海陽町:牟岐町:美波町:那賀町:阿南市",
            "370000 香川県 370000:香川県:高松市|さぬき市:まんのう町:三木町:三豊市:丸亀市:善通寺市:土庄町:坂出市:多度津町:宇多津町:小豆島町:東かがわ市:琴平町:直島町:綾川町:観音寺市:高松市",
            "380000 愛媛県 380010:中予:松山市|久万高原町:伊予市:東温市:松前町:松山市:砥部町 380020:東予|上島町:今治市:四国中央市:新居浜市:西条市 380030:南予|伊方町:八幡浜市:内子町:大洲市:宇和島市:愛南町:松野町:西予市:鬼北町",
            "390000 高知県 390010:中部:高知市|いの町:仁淀川町:佐川町:南国市:土佐市:土佐町:大川村:大豊町:日高村:本山町:越知町:須崎市:香南市:香美市:高知市 390020:東部|北川村:奈半利町:安田町:安芸市:室戸市:東洋町:田野町:芸西村:馬路村 390030:西部|三原村:中土佐町:四万十市:四万十町:土佐清水市:大月町:宿毛市:檮原町:津野町:黒潮町",
            "400000 福岡県 400010:福岡地方:福岡市|久山町:古賀市:大野城市:太宰府市:宇美町:宗像市:志免町:新宮町:春日市:福岡市:福津市:筑紫野市:篠栗町:粕屋町:糸島市:那珂川市:須恵町 400020:北九州地方:北九州市|みやこ町:上毛町:中間市:北九州市:吉富町:岡垣町:水巻町:築上町:芦屋町:苅田町:行橋市:豊前市:遠賀町 400030:筑豊地方|嘉麻市:大任町:宮若市:小竹町:川崎町:桂川町:添田町:田川市:直方市:福智町:糸田町:赤村:鞍手町:飯塚市:香春町 400040:筑後地方:久留米市|うきは市:みやま市:久留米市:八女市:大刀洗町:大川市:大木町:大牟田市:小郡市:広川町:朝倉市:東峰村:柳川市:筑前町:筑後市",
            "410000 佐賀県 410010:南部:佐賀市|みやき町:上峰町:佐賀市:吉野ヶ里町:基山町:多久市:大町町:太良町:嬉野市:小城市:武雄市:江北町:白石町:神埼市:鳥栖市:鹿島市 410020:北部|伊万里市:唐津市:有田町:玄海町",
            "420000 長崎県 420010:南部:長崎市|南島原市:大村市:島原市:時津町:西海市:諫早市:長与町:長崎市:雲仙市 420020:北部:佐世保市|佐々町:佐世保市:川棚町:平戸市:東彼杵町:松浦市:波佐見町 420030:壱岐・対馬|壱岐市:対馬市 420040:五島:佐世保市|五島市:佐世保市:小値賀町:新上五島町:西海市",
            "430000 熊本県 430010:熊本地方:熊本市|八代市:南関町:合志市:和水町:嘉島町:大津町:宇土市:宇城市:山都町:山鹿市:御船町:氷川町:熊本市:玉名市:玉東町:甲佐町:益城町:美里町:荒尾市:菊池市:菊陽町:西原村:長洲町 430020:阿蘇地方:阿蘇市|南小国町:南阿蘇村:小国町:産山村:阿蘇市:高森町 430030:天草・芦北地方|上天草市:天草市:水俣市:津奈木町:芦北町:苓北町 430040:球磨地方|あさぎり町:五木村:人吉市:多良木町:山江村:水上村:湯前町:球磨村:相良村:錦町",
            "440000 大分県 440010:中部:別府市:大分市|別府市:大分市:日出町:杵築市:津久見市:由布市:臼杵市 440020:北部|中津市:国東市:姫島村:宇佐市:豊後高田市 440030:西部|九重町:日田市:玖珠町:竹田市 440040:南部|佐伯市:豊後大野市",
            "450000 宮崎県 450010:南部平野部:宮崎市|串間市:国富町:宮崎市:日南市:綾町 450020:北部平野部|川南町:延岡市:新富町:日向市:木城町:西都市:都農町:門川町:高鍋町 450030:南部山沿い|えびの市:三股町:小林市:都城市:高原町 450040:北部山沿い|五ヶ瀬町:日之影町:椎葉村:美郷町:西米良村:諸塚村:高千穂町",
            "460100 鹿児島県 460010:薩摩地方:鹿児島市|いちき串木野市:さつま町:伊佐市:出水市:南さつま市:南九州市:姶良市:指宿市:日置市:枕崎市:湧水町:薩摩川内市:長島町:阿久根市:霧島市:鹿児島市 460020:大隅地方|南大隅町:垂水市:大崎町:志布志市:曽於市:東串良町:肝付町:錦江町:鹿屋市 460030:種子島・屋久島地方|三島村:中種子町:南種子町:屋久島町:西之表市 460040:奄美地方:奄美市|与論町:伊仙町:十島村:和泊町:喜界町:大和村:天城町:奄美市:宇検村:徳之島町:瀬戸内町:知名町:龍郷町",
            "471000 沖縄県 471010:本島中南部:沖縄市:那覇市|うるま市:与那原町:中城村:八重瀬町:北中城村:北谷町:南城市:南風原町:嘉手納町:宜野湾市:座間味村:沖縄市:浦添市:渡名喜村:渡嘉敷村:粟国村:糸満市:西原町:読谷村:豊見城市:那覇市 471020:本島北部:名護市|今帰仁村:伊平屋村:伊是名村:伊江村:名護市:国頭村:大宜味村:宜野座村:恩納村:本部町:東村:金武町 471030:久米島|久米島町",
            "472000 沖縄県 472000:大東島地方|北大東村:南大東村",
            "473000 沖縄県 473000:宮古島地方:宮古島市:宮古島|多良間村:宮古島市",
            "474000 沖縄県 474010:石垣島地方:石垣市:石垣島|石垣市:竹富町 474020:与那国島地方|与那国町",
        };
    }
}

