using System.Reflection;

namespace AiSniProxy.App.ViewModels;

public sealed class AboutViewModel : ViewModelBase
{
    public string Title => "SniGate";

    public string Subtitle => "Локальный клиент SNI-маршрутизации для доступа к ИИ-сервисам";

    public string Version => "версия " + (Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "1.0.0");

    public string OriginalProjectUrl => "https://github.com/SteepMans/ai-sni-proxy";

    public string License => "MIT License";
}
