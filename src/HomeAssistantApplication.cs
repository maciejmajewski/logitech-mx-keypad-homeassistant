namespace Loupedeck.HomeAssistantPlugin;

// The Plugin Service expects every plugin to declare a client application.
// This plugin is not tied to one (its keys work whatever app is in front),
// so the class names no process or bundle.
public class HomeAssistantApplication : ClientApplication
{
    public override ClientApplicationStatus GetApplicationStatus() => ClientApplicationStatus.Unknown;

    protected override string GetProcessName() => string.Empty;

    protected override string GetBundleName() => string.Empty;
}
