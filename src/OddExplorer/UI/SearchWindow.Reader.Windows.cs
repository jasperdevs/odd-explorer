using System.Windows.Automation;
using System.Windows.Automation.Peers;

namespace OddExplorer.UI;

internal sealed partial class SearchWindow
{
    partial void TellReader(string sentence)
    {
        if (AutomationPeer.ListenerExists(AutomationEvents.Notification))
            UIElementAutomationPeer.CreatePeerForElement(_box)?.RaiseNotificationEvent(AutomationNotificationKind.Other, AutomationNotificationProcessing.MostRecent, sentence, "OddExplorer.Result");
    }
}
