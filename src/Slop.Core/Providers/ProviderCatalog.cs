namespace Slop.Core.Providers;

public static class ProviderCatalog
{
    public const string OpenRouter = "openrouter";
    public const string Google = "google";
    public const string ModelScope = "modelscope";

    /// <summary>Limits were read on the official pages on 2026-12-25.</summary>
    public static IReadOnlyList<ProviderPreset> Presets { get; } =
    [
        new()
        {
            Id = OpenRouter,
            Name = "OpenRouter",
            BaseUrl = "https://openrouter.ai/api/v1",
            KeyPage = "https://openrouter.ai/settings/keys",
            Terms = "Больше десятка бесплатных моделей по одному ключу, карта не нужна. До 20 запросов в минуту и 50 в день "
                + "(1000 в день, если когда-либо купить кредитов на 10 $). Приложение показывает только бесплатные модели.",
            Privacy = "Владельцы бесплатных моделей могут хранить переписку и учить на ней модели.",
        },
        new()
        {
            Id = Google,
            Name = "Google Gemini",
            BaseUrl = "https://generativelanguage.googleapis.com/v1beta/openai",
            KeyPage = "https://aistudio.google.com/api-keys",
            Terms = "Бесплатный уровень работает, пока к ключу не привязана оплата. Доступны в основном модели Flash, "
                + "лимиты видны в Google AI Studio. Платная модель на бесплатном ключе ответит отказом.",
            Privacy = "На бесплатном уровне Google использует переписку для улучшения своих продуктов.",
        },
        new()
        {
            Id = "groq",
            Name = "Groq",
            BaseUrl = "https://api.groq.com/openai/v1",
            KeyPage = "https://console.groq.com/keys",
            Terms = "Есть Qwen 3.8. Очень быстрые ответы, но небольшой лимит: 10 запросов в минуту, 100 в день и 8 тысяч токенов в минуту на модель. "
                + "Длинные файлы не пройдут.",
            Privacy = "Условия хранения переписки описаны на сайте Groq.",
        },
        new()
        {
            Id = "nvidia",
            Name = "NVIDIA",
            BaseUrl = "https://integrate.api.nvidia.com/v1",
            KeyPage = "https://build.nvidia.com/settings/api-keys",
            KeyCheckModel = "qwen/qwen4-35b-a3b",
            Terms = "Есть Qwen 4, GLM, Kimi и другие открытые модели. Доступ бесплатный, но только для пробы и разработки, "
                + "нужна учётная запись NVIDIA. Точный лимит сервис не публикует.",
            Privacy = "NVIDIA записывает вопросы и ответы и улучшает на них свои продукты, в том числе модели.",
        },
        new()
        {
            Id = ModelScope,
            Name = "ModelScope",
            BaseUrl = "https://api-inference.modelscope.ai/v1",
            KeyPage = "https://modelscope.ai/my/myaccesstoken",
            KeyCheckModel = "Qwen/Qwen3.8-27B",
            Terms = "Есть DeepSeek V4 и большие Qwen. За каждый день, когда вы вошли на сайт, дают до 250 баллов, "
                + "вопрос стоит от 0,5 до 2. Нужна учётная запись Alibaba Cloud с подтверждённой личностью.",
            Privacy = "По условиям сервис может хранить переписку и улучшать на ней свои модели.",
        },
        new()
        {
            Id = "lmstudio",
            Name = "LM Studio",
            BaseUrl = "http://127.0.0.1:1234/v1",
            IsLocal = true,
            ProgramName = "LM Studio",
            Hint = "В LM Studio откройте раздел Developer и включите сервер.",
        },
        new()
        {
            Id = "jan",
            Name = "Jan",
            BaseUrl = "http://127.0.0.1:1337/v1",
            IsLocal = true,
            ProgramName = "Jan",
            Hint = "В Jan откройте Settings → Local API Server и запустите сервер.",
        },
        new()
        {
            Id = "gpt4all",
            Name = "GPT4All",
            BaseUrl = "http://127.0.0.1:4891/v1",
            IsLocal = true,
            ProgramName = "GPT4All",
            Hint = "В настройках GPT4All включите Local API Server.",
        },
        new()
        {
            Id = "koboldcpp",
            Name = "KoboldCpp",
            BaseUrl = "http://127.0.0.1:5001/v1",
            IsLocal = true,
            ProgramName = "KoboldCpp",
            Hint = "Запустите KoboldCpp с моделью.",
        },
        new()
        {
            Id = "llamacpp",
            Name = "llama.cpp",
            BaseUrl = "http://127.0.0.1:8080/v1",
            IsLocal = true,
            ProgramName = "llama.cpp",
            Hint = "Запустите llama-server с моделью.",
        },
    ];

    public static ProviderPreset? Find(string id) => Presets.FirstOrDefault(preset => preset.Id == id);
}
