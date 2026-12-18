namespace OhMyLockScreen.FutariNo.Abstractions.Services;

internal interface IShellExperienceDispatcherSession : IDisposable
{
    int IsRegisteredApp(string appUserModelId, out bool isRegistered);

    int RegisterForShellExperienceViewEvents(string appUserModelId, string experienceId, out long token);

    int UnregisterForShellExperienceViewEvents(long token);

    int SetDefaultHandlerForAppUserModelId(long token);
}
