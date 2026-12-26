using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace FancyADBMirror.App.Controls;

/// <summary>Border с автоматизационным peer для UIA (AutomationId/Name/HelpText).</summary>
public sealed class AccessibleBorder : Border
{
    protected override AutomationPeer OnCreateAutomationPeer() => new AccessibleElementPeer(this);
}

public sealed class AccessibleElementPeer : FrameworkElementAutomationPeer
{
    public AccessibleElementPeer(FrameworkElement owner) : base(owner) { }

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Image;

    protected override string GetClassNameCore() => Owner.GetType().Name;

    protected override bool IsControlElementCore() => true;

    protected override bool IsContentElementCore() => true;
}
