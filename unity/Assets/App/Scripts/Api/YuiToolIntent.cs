using System.Text.RegularExpressions;

namespace YuiPhysicalAI.Api
{
    // Local suggestion only. It never edits the user's text or authorizes a tool call.
    public static class YuiToolIntent
    {
        private const string Request = @"^(?:(?:can|could|would|will) you )?(?:please )?";
        private const string End = @"(?:ください|下さい|ほしい|欲しい|くれ(?:る|ますか)?|もらえますか|いただけますか|ね)?[。！？!?.\s]*$";
        private const string Make = @"(?:作って|つくって|作成して|生成して)";
        private const string File = @"(?:(?<![a-z])(?:xlsx|excel|csv|tsv|pdf|docx|pptx?|powerpoint|spreadsheet|word(?= (?:document|file)|[^a-z ]|$))(?![a-z])|エクセル|パワポ|パワーポイント|スプレッドシート|ワード文書)";
        private const string Visual = @"(?:画像|イラスト|ドット絵|絵|アイコン|壁紙|ロゴ|写真|ポスター)";
        private const string VisualEn = @"\b(?:image|picture|photo|illustration|pixel art|portrait|icon|wallpaper|logo|poster|drawing)\b";

        public static YuiOpenAiAction Suggest(string message, string documentName, bool hasImage)
        {
            if (string.IsNullOrWhiteSpace(message) || message.Length > 512) return YuiOpenAiAction.Chat;
            var text = Regex.Replace(message.Trim().ToLowerInvariant(), @"\s+", " ");
            bool Has(string pattern) => Regex.IsMatch(text, pattern);

            // Leave commands, quoted examples, negated requests and how-to questions alone.
            if (Has(@"^[/／>]|[「」『』“”""\x60]|(?:^| )['‘]|/(?:image|analyze|search)\b") ||
                Has(@"ない|なくて|しなく|せず|不要|やめ|禁止|方法|仕方|り方|き方|どうや|教えて|説明して|プロンプト|翻訳|例文") ||
                Has(@"\b(?:not|never|without|no|don['’]t|shouldn['’]t|how|tutorial|prompt|translate|example|instructions)\b"))
                return YuiOpenAiAction.Chat;

            bool hasDocument = !string.IsNullOrWhiteSpace(documentName);
            if (Has(File + @"(?:形式|ファイル)?(?:にして|で出して|に変換して|にまとめて|に書き出して|で表にして)" + End) ||
                Has(File + @"(?:形式|ファイル|文書|シート|の?資料|の?表)?(?:を|(?:で|として).{0,30})?(?:" + Make + @"|出力して|保存して|書き出して)" + End) ||
                Has(Request + @"(?:create|generate|make|export|save|convert|produce)\b.{0,80}" + File))
                return YuiOpenAiAction.Analyze;

            // Plain questions about a document (and ordinary arithmetic) stay in chat.
            if (hasDocument || Has(@"\d\s*[,、;:]\s*\d"))
            {
                if (Has(@"(?:(?:集計|分析|合計|計算|可視化)して|グラフ(?:化して|にして|を?(?:作って|描いて|作成して|生成して)))" + End) ||
                    Has(Request + @"(?:analy[sz]e|aggregate|sum|total|calculate|plot|graph|visuali[sz]e)\b") ||
                    Has(Request + @"(?:create|make|draw|generate)\b.{0,48}\b(?:graph|chart|plot)\b"))
                    return YuiOpenAiAction.Analyze;
            }
            if (hasDocument || Has(@"グラフ|図表|\b(?:chart|graph|conclusion|conclusions|card)\b")) return YuiOpenAiAction.Chat;

            if (hasImage && !Has(@"文章|文面|テキスト|\b(?:text|essay|sentence|paragraph)\b") &&
                (Has(@"(?:編集して|加工して|切り抜いて|トリミングして|描き直して|透過して|明るくして|暗くして)" + End) ||
                Has(@"(?:背景|色|髪|空|服|写真|画像).{0,24}(?:変えて|変更して|消して|削除して|透明にして)" + End) ||
                Has(@"(?:背景|髪色|空|服)を.{1,16}にして" + End) ||
                Has(@"(?:風|ドット絵|イラスト|水彩画|白黒|モノクロ|セピア|[赤青白黒緑黄紫]色?)にして" + End) ||
                Has(Request + @"(?:edit|crop|retouch|recolor|redraw|rotate|resize)\b") ||
                Has(Request + @"(?:remove|change|replace|make|turn)\b.{0,48}\b(?:background|image|photo|picture|color|it into)\b")))
                return YuiOpenAiAction.Image;

            if (!hasImage && Has(@"(?:この|その|元の|添付(?:した|の)?|さっきの)" + Visual + @"|\b(?:this|that|attached|original) " + VisualEn)) return YuiOpenAiAction.Chat;
            if (Has(@"描いて" + End) || Has(Visual + @".{0,16}" + Make + End) ||
                Has(Request + @"(?:draw|paint|illustrate|sketch) .+") ||
                Has(Request + @"(?:generate|create|make|design)\b.{0,64}" + VisualEn))
                return YuiOpenAiAction.Image;
            return YuiOpenAiAction.Chat;
        }
    }
}
