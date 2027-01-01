using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace YuiPhysicalAI.Api
{
    [Serializable]
    public sealed class HealthResponse
    {
        [JsonProperty("status")]
        public string Status { get; set; }

        [JsonProperty("version")]
        public string Version { get; set; }

        [JsonProperty("api_schema_version")]
        public string ApiSchemaVersion { get; set; }

        [JsonProperty("min_client_schema_version")]
        public string MinClientSchemaVersion { get; set; }

        [JsonProperty("database")]
        public string Database { get; set; }

        [JsonProperty("providers")]
        public Dictionary<string, object> Providers { get; set; }

        [JsonProperty("features")]
        public Dictionary<string, bool> Features { get; set; }
    }

    [Serializable]
    public sealed class ConfigResponse
    {
        [JsonProperty("character_name")]
        public string CharacterName { get; set; }

        [JsonProperty("chat_provider")]
        public string ChatProvider { get; set; }

        [JsonProperty("chat_providers")]
        public List<string> ChatProviders { get; set; }

        [JsonProperty("vision_provider")]
        public string VisionProvider { get; set; }

        [JsonProperty("vision_providers")]
        public List<string> VisionProviders { get; set; }

        [JsonProperty("tts_provider")]
        public string TtsProvider { get; set; }

        [JsonProperty("tts_providers")]
        public List<string> TtsProviders { get; set; }

        [JsonProperty("tts_recommendation")]
        public Dictionary<string, string> TtsRecommendation { get; set; }

        [JsonProperty("tts_voice_options")]
        public Dictionary<string, List<TtsVoiceOption>> TtsVoiceOptions { get; set; }

        [JsonProperty("tts_default_voice")]
        public Dictionary<string, int> TtsDefaultVoice { get; set; }

        [JsonProperty("stt_provider")]
        public string SttProvider { get; set; }

        [JsonProperty("stt_providers")]
        public List<string> SttProviders { get; set; }

        [JsonProperty("default_user_id")]
        public string DefaultUserId { get; set; }

        [JsonProperty("limits")]
        public Dictionary<string, int> Limits { get; set; }
    }

    [Serializable]
    public sealed class TtsVoiceOption
    {
        [JsonProperty("provider")]
        public string Provider { get; set; }

        [JsonProperty("id")]
        public int Id { get; set; }

        [JsonProperty("label")]
        public string Label { get; set; }

        [JsonProperty("gender")]
        public string Gender { get; set; }

        [JsonProperty("style")]
        public string Style { get; set; }

        [JsonProperty("release_review")]
        public string ReleaseReview { get; set; }
    }

    [Serializable]
    public sealed class ProviderStatusResponse
    {
        [JsonProperty("chat_provider")]
        public string ChatProvider { get; set; } = "openai";

        [JsonProperty("status")]
        public string Status { get; set; }

        [JsonProperty("backend")]
        public ProviderSystemStatus Backend { get; set; }

        [JsonProperty("database")]
        public ProviderSystemStatus Database { get; set; }

        [JsonProperty("providers")]
        public Dictionary<string, ProviderStatusItem> Providers { get; set; }
    }

    [Serializable]
    public sealed class ProviderSystemStatus
    {
        [JsonProperty("status")]
        public string Status { get; set; }

        [JsonProperty("detail")]
        public string Detail { get; set; }
    }

    [Serializable]
    public sealed class ProviderStatusItem
    {
        [JsonProperty("selectable")]
        public bool Selectable { get; set; }

        [JsonProperty("engine")]
        public string Engine { get; set; }

        [JsonProperty("status")]
        public string Status { get; set; }

        [JsonProperty("detail")]
        public string Detail { get; set; }

        [JsonProperty("category")]
        public string Category { get; set; }

        [JsonProperty("requires_api_key")]
        public bool RequiresApiKey { get; set; }

        [JsonProperty("is_local")]
        public bool IsLocal { get; set; }

        [JsonProperty("base_url")]
        public string BaseUrl { get; set; }

        [JsonProperty("chat_model")]
        public string ChatModel { get; set; }

        [JsonProperty("vision_model")]
        public string VisionModel { get; set; }

        [JsonProperty("stt_model")]
        public string SttModel { get; set; }

        [JsonProperty("realtime_model")]
        public string RealtimeModel { get; set; }

        [JsonProperty("version")]
        public string Version { get; set; }

        [JsonProperty("speakers")]
        public int? Speakers { get; set; }
    }

    [Serializable]
    public sealed class RealtimeStatusResponse
    {
        [JsonProperty("configured")]
        public bool Configured { get; set; }

        [JsonProperty("default_mode")]
        public string DefaultMode { get; set; }

        [JsonProperty("voice_model")]
        public string VoiceModel { get; set; }

        [JsonProperty("translation_model")]
        public string TranslationModel { get; set; }

        [JsonProperty("transcription_model")]
        public string TranscriptionModel { get; set; }

        [JsonProperty("modes")]
        public List<string> Modes { get; set; }

        [JsonProperty("warning")]
        public string Warning { get; set; }
    }

    [Serializable]
    public sealed class RealtimeProbeRequest
    {
        [JsonProperty("mode")]
        public string Mode { get; set; } = "voice";

        [JsonProperty("connect")]
        public bool Connect { get; set; }
    }

    [Serializable]
    public sealed class RealtimeProbeResponse
    {
        [JsonProperty("ok")]
        public bool Ok { get; set; }

        [JsonProperty("mode")]
        public string Mode { get; set; }

        [JsonProperty("model")]
        public string Model { get; set; }

        [JsonProperty("endpoint")]
        public string Endpoint { get; set; }

        [JsonProperty("connected")]
        public bool Connected { get; set; }

        [JsonProperty("first_event_type")]
        public string FirstEventType { get; set; }

        [JsonProperty("message")]
        public string Message { get; set; }
    }

    [Serializable]
    public sealed class RealtimeAudioResponse
    {
        [JsonProperty("text")]
        public string Text { get; set; }

        [JsonProperty("input_text")]
        public string InputText { get; set; }

        [JsonProperty("audio_base64")]
        public string AudioBase64 { get; set; }

        [JsonProperty("audio_format")]
        public string AudioFormat { get; set; }

        [JsonProperty("sample_rate")]
        public int SampleRate { get; set; } = 24000;

        [JsonProperty("events")]
        public List<string> Events { get; set; }
    }

    [Serializable]
    public sealed class RequestContext
    {
        [JsonProperty("vision_result_id")]
        public string VisionResultId { get; set; }

        [JsonProperty("screen_context")]
        public string ScreenContext { get; set; }

        [JsonProperty("extra")]
        public Dictionary<string, object> Extra { get; set; } = new Dictionary<string, object>();
    }

    [Serializable]
    public sealed class ChatRequest
    {
        // Per-turn only. Never serialize a forecast area or a route to a chat provider.
        [JsonIgnore] internal YuiDailyQuery DedicatedLookup { get; set; }
        [JsonIgnore] internal YuiResearchThread ResearchSource { get; set; }
        [JsonIgnore] internal string ResearchCriteria => ResearchSource?.Criteria;
        [JsonIgnore] internal DateTimeOffset? VerifiedLocalTime { get; set; }
        [JsonProperty("language_code")] public string LanguageCode { get; set; } = "ja";
        [JsonProperty("character_id")] public string CharacterId;
        [JsonProperty("shared_character_id")] public string SharedCharacterId;
        [JsonProperty("session_id")] public string SessionId;
        [JsonProperty("task_id")] public string TaskId;
        [JsonProperty("request_id")]
        public string RequestId { get; set; }

        [JsonProperty("user_id")]
        public string UserId { get; set; } = "local_user";

        [JsonProperty("message")]
        public string Message { get; set; }

        [JsonProperty("context")]
        public RequestContext Context { get; set; } = new RequestContext();

        [JsonProperty("mode")]
        public string Mode { get; set; } = "standard";

        [JsonProperty("secret")]
        public bool Secret { get; set; }

        [JsonProperty("custom_instruction")]
        public string CustomInstruction { get; set; } = "";

        [JsonProperty("response_instruction")]
        public string ResponseInstruction { get; set; } = "";

        [JsonProperty("character_name")]
        public string CharacterName { get; set; } = "";
    }

    [Serializable]
    public sealed class ChatResponse
    {
        // Presentation only. Do not allow a server to change the scroll position.
        [JsonIgnore] internal bool ShowBeginning { get; set; }

        [JsonProperty("text")]
        public string Text { get; set; }

        [JsonProperty("spoken_text")]
        public string SpokenText { get; set; }

        [JsonProperty("face")]
        public string Face { get; set; }

        [JsonProperty("animation")]
        public string Animation { get; set; }

        [JsonProperty("voice_style")]
        public string VoiceStyle { get; set; }

        [JsonProperty("should_use_vision")]
        public bool ShouldUseVision { get; set; }

        [JsonProperty("memory_action")]
        public string MemoryAction { get; set; }

        [JsonProperty("should_tts")]
        public bool ShouldTts { get; set; }

        [JsonProperty("shared_canonical")]
        public bool SharedCanonical { get; set; }
    }

    [Serializable]
    public sealed class BackendVoiceProfile { [JsonProperty("id")] public string Id; [JsonProperty("name")] public string Name; [JsonProperty("provider")] public string Provider; }
    public sealed class BackendVoiceProfiles { [JsonProperty("items")] public BackendVoiceProfile[] Items; }

    public sealed class TtsRequest
    {
        [JsonProperty("request_id")]
        public string RequestId { get; set; }

        [JsonProperty("provider")]
        public string Provider { get; set; }

        [JsonProperty("voice_profile_id")]
        public string VoiceProfileId { get; set; }
        // A selected Backend profile supplies its own speaker ID. Legacy requests retain it.
        public bool ShouldSerializeSpeakerId() => string.IsNullOrEmpty(VoiceProfileId);

        [JsonProperty("text")]
        public string Text { get; set; }

        [JsonProperty("speaker_id")]
        public int SpeakerId { get; set; } = 1;

        [JsonProperty("speed_scale")]
        public float? SpeedScale { get; set; }

        [JsonProperty("pitch_scale")]
        public float? PitchScale { get; set; }

        [JsonProperty("intonation_scale")]
        public float? IntonationScale { get; set; }

        [JsonProperty("volume_scale")]
        public float? VolumeScale { get; set; }

        [JsonProperty("pre_phoneme_length")]
        public float? PrePhonemeLength { get; set; }

        [JsonProperty("post_phoneme_length")]
        public float? PostPhonemeLength { get; set; }

        [JsonProperty("voice_instruct")]
        public string VoiceInstruct { get; set; }

        [JsonProperty("voice_gender")]
        public string VoiceGender { get; set; }

        [JsonProperty("voice_lang_code")]
        public string VoiceLangCode { get; set; }
    }

    [Serializable]
    public sealed class TtsResponse
    {
        [JsonProperty("audio_url")]
        public string AudioUrl { get; set; }

        [JsonProperty("format")]
        public string Format { get; set; }

        [JsonProperty("duration_ms")]
        public int? DurationMs { get; set; }
    }

    [Serializable]
    public sealed class SttResponse
    {
        [JsonProperty("text")]
        public string Text { get; set; }

        [JsonProperty("confidence")]
        public float? Confidence { get; set; }
    }

    [Serializable]
    public sealed class VisionObject
    {
        [JsonProperty("type")]
        public string Type { get; set; }

        [JsonProperty("brand_or_type")]
        public string BrandOrType { get; set; }

        [JsonProperty("color")]
        public string Color { get; set; }

        [JsonProperty("shape")]
        public string Shape { get; set; }

        [JsonProperty("position")]
        public string Position { get; set; }

        [JsonProperty("visible_details")]
        public List<string> VisibleDetails { get; set; } = new List<string>();

        [JsonProperty("estimated_total_volume_ml")]
        public int? EstimatedTotalVolumeMl { get; set; }

        [JsonProperty("estimated_remaining_ratio")]
        public float? EstimatedRemainingRatio { get; set; }

        [JsonProperty("estimated_consumed_ml")]
        public int? EstimatedConsumedMl { get; set; }

        [JsonProperty("confidence")]
        public string Confidence { get; set; }
    }

    [Serializable]
    public sealed class VisionStructured
    {
        [JsonProperty("objects")]
        public List<VisionObject> Objects { get; set; } = new List<VisionObject>();

        [JsonProperty("extra")]
        public Dictionary<string, object> Extra { get; set; } = new Dictionary<string, object>();
    }

    [Serializable]
    public sealed class VisionResponse
    {
        [JsonProperty("vision_result_id")]
        public string VisionResultId { get; set; }

        [JsonProperty("summary")]
        public string Summary { get; set; }

        [JsonProperty("structured")]
        public VisionStructured Structured { get; set; }

        [JsonProperty("created_at")]
        public string CreatedAt { get; set; }
    }

    [Serializable]
    public sealed class MemorySaveRequest
    {
        [JsonProperty("character_id")]
        public string CharacterId { get; set; }

        [JsonProperty("user_id")]
        public string UserId { get; set; } = "local_user";

        [JsonProperty("content")]
        public string Content { get; set; }

        [JsonProperty("importance")]
        public int Importance { get; set; } = 3;

        [JsonProperty("tags")]
        public List<string> Tags { get; set; } = new List<string>();
    }

    [Serializable]
    public sealed class MemorySearchRequest
    {
        [JsonProperty("offset")]
        public int Offset { get; set; }

        [JsonProperty("character_id")]
        public string CharacterId { get; set; }

        [JsonProperty("user_id")]
        public string UserId { get; set; } = "local_user";

        [JsonProperty("query")]
        public string Query { get; set; }

        [JsonProperty("limit")]
        public int Limit { get; set; } = 5;
    }

    [Serializable]
    public sealed class MemoryItem
    {
        [JsonProperty("id")]
        public string Id { get; set; }

        [JsonProperty("content")]
        public string Content { get; set; }

        [JsonProperty("importance")]
        public int Importance { get; set; }

        [JsonProperty("tags")]
        public List<string> Tags { get; set; }
    }

    [Serializable]
    public sealed class MemorySearchResponse
    {
        [JsonProperty("items")]
        public List<MemoryItem> Items { get; set; }
    }

    [Serializable]
    public sealed class UsageLimits
    {
        [JsonProperty("chat_count")]
        public int ChatCount { get; set; }

        [JsonProperty("vision_count")]
        public int VisionCount { get; set; }

        [JsonProperty("stt_minutes")]
        public int SttMinutes { get; set; }

        [JsonProperty("tts_count")]
        public int TtsCount { get; set; }
    }

    [Serializable]
    public sealed class UsageResponse
    {
        [JsonProperty("date")]
        public string Date { get; set; }

        [JsonProperty("chat_count")]
        public int ChatCount { get; set; }

        [JsonProperty("vision_count")]
        public int VisionCount { get; set; }

        [JsonProperty("stt_minutes")]
        public float SttMinutes { get; set; }

        [JsonProperty("tts_count")]
        public int TtsCount { get; set; }

        [JsonProperty("limits")]
        public UsageLimits Limits { get; set; }
    }

    [Serializable]
    public sealed class ConversationItem
    {
        [JsonProperty("role")]
        public string Role { get; set; }

        [JsonProperty("message")]
        public string Message { get; set; }

        [JsonProperty("created_at")]
        public string CreatedAt { get; set; }
    }

    [Serializable]
    public sealed class RecentConversationsResponse
    {
        [JsonProperty("items")]
        public List<ConversationItem> Items { get; set; }
    }

    [Serializable]
    public sealed class ClearConversationsResponse
    {
        [JsonProperty("status")]
        public string Status { get; set; }

        [JsonProperty("conversations")]
        public int Conversations { get; set; }

        [JsonProperty("chat_responses")]
        public int ChatResponses { get; set; }

        [JsonProperty("memories")]
        public int Memories { get; set; }
    }

    [Serializable]
    public sealed class WeatherLocation
    {
        [JsonProperty("name")]
        public string Name { get; set; }

        [JsonProperty("country")]
        public string Country { get; set; }

        [JsonProperty("admin1")]
        public string Admin1 { get; set; }

        [JsonProperty("latitude")]
        public double Latitude { get; set; }

        [JsonProperty("longitude")]
        public double Longitude { get; set; }

        [JsonProperty("timezone")]
        public string Timezone { get; set; }
    }

    [Serializable]
    public sealed class WeatherCurrent
    {
        [JsonProperty("time")]
        public string Time { get; set; }

        [JsonProperty("temperature")]
        public float? Temperature { get; set; }

        [JsonProperty("temperature_unit")]
        public string TemperatureUnit { get; set; }

        [JsonProperty("relative_humidity")]
        public int? RelativeHumidity { get; set; }

        [JsonProperty("relative_humidity_unit")]
        public string RelativeHumidityUnit { get; set; }

        [JsonProperty("apparent_temperature")]
        public float? ApparentTemperature { get; set; }

        [JsonProperty("apparent_temperature_unit")]
        public string ApparentTemperatureUnit { get; set; }

        [JsonProperty("precipitation")]
        public float? Precipitation { get; set; }

        [JsonProperty("precipitation_unit")]
        public string PrecipitationUnit { get; set; }

        [JsonProperty("weather_code")]
        public int? WeatherCode { get; set; }

        [JsonProperty("wind_speed")]
        public float? WindSpeed { get; set; }

        [JsonProperty("wind_speed_unit")]
        public string WindSpeedUnit { get; set; }
    }

    [Serializable]
    public sealed class WeatherCurrentResponse
    {
        [JsonProperty("provider")]
        public string Provider { get; set; }

        [JsonProperty("location")]
        public WeatherLocation Location { get; set; }

        [JsonProperty("current")]
        public WeatherCurrent Current { get; set; }
    }

    public sealed class ChatSpeechResult
    {
        public ChatResponse Chat { get; set; }
        public TtsResponse Tts { get; set; }
        public UnityEngine.AudioClip AudioClip { get; set; }
    }
}
