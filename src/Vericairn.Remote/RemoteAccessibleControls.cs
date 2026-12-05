// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Automation.Peers;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Selection;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Vericairn.Remote;

/// <summary>A heading whose level is spoken by mobile bridges that omit the heading property.</summary>
public sealed class RemoteHeading : TextBlock
{
    /// <inheritdoc />
    protected override Type StyleKeyOverride => typeof(TextBlock);
    /// <inheritdoc />
    protected override AutomationPeer OnCreateAutomationPeer() => new HeadingPeer(this);

    internal static string? NameWithLevel(string? name, int level) =>
        level > 0 && name is { Length: > 0 } ? $"{name}, heading level {level}" : name;

    private sealed class HeadingPeer(RemoteHeading owner) : TextBlockAutomationPeer(owner)
    {
        protected override string GetClassNameCore() => nameof(TextBlock);
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Header;

        protected override string GetNameCore() => NameWithLevel(base.GetNameCore(), GetHeadingLevel()) ?? string.Empty;
    }
}

/// <summary>An action row that can receive return focus while its action is disabled.</summary>
public sealed class RemoteFocusGroup : StackPanel
{
    /// <inheritdoc />
    protected override AutomationPeer OnCreateAutomationPeer() => new FocusGroupPeer(this);

    private sealed class FocusGroupPeer(RemoteFocusGroup owner) : ControlAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;
    }
}

/// <summary>A checkbox that also speaks its role and state on VoiceOver.</summary>
public sealed class RemoteCheckBox : CheckBox
{
    /// <inheritdoc />
    protected override Type StyleKeyOverride => typeof(CheckBox);
    /// <inheritdoc />
    protected override AutomationPeer OnCreateAutomationPeer() => CreateBridgePeer(OperatingSystem.IsIOS());

    // Android's bridge uses IValueProvider.Value as the node's text in place of its name.
    internal AutomationPeer CreateBridgePeer(bool voiceOver) =>
        voiceOver ? new SpokenCheckStatePeer(this) : new CheckStatePeer(this, voiceOver: false);

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsCheckedProperty && ControlAutomationPeer.FromElement(this) is CheckStatePeer peer)
        {
            if (peer is SpokenCheckStatePeer)
                peer.RaisePropertyChangedEvent(ValuePatternIdentifiers.ValueProperty,
                    SpokenCheckStatePeer.SpokenState(change.GetOldValue<bool?>()), SpokenCheckStatePeer.SpokenState(IsChecked));
            else
                RemoteAndroidAutomation.RefreshState(peer);
        }
    }

    private class CheckStatePeer(RemoteCheckBox owner, bool voiceOver) : ToggleButtonAutomationPeer(owner), IToggleProvider
    {
        // The Android bridge forwards this string directly to AccessibilityNodeInfo.
        protected override string GetClassNameCore() => "android.widget.CheckBox";
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.CheckBox;

        protected override string? GetHelpTextCore()
        {
            string? hint = base.GetHelpTextCore();
            return voiceOver ? hint : RemoteAndroidAutomation.NameWithHelp(GetName(), hint);
        }

        ToggleState IToggleProvider.ToggleState => owner.IsChecked switch
        {
            true => ToggleState.On,
            false => ToggleState.Off,
            null => ToggleState.Indeterminate,
        };

        void IToggleProvider.Toggle()
        {
            if (owner.IsEffectivelyEnabled)
                owner.OnClick();
        }
    }

    private sealed class SpokenCheckStatePeer(RemoteCheckBox owner) : CheckStatePeer(owner, voiceOver: true), IValueProvider
    {
        private RemoteCheckBox CheckOwner => (RemoteCheckBox)Owner;

        protected override string GetClassNameCore() => nameof(CheckBox);

        // The iOS bridge has no native checkbox trait.
        protected override string GetNameCore() =>
            base.GetNameCore() is { Length: > 0 } name ? $"{name}, checkbox" : "Checkbox";

        bool IValueProvider.IsReadOnly => true;
        string IValueProvider.Value => SpokenState(CheckOwner.IsChecked);
        void IValueProvider.SetValue(string? value) => throw new InvalidOperationException("Use the checkbox to change its state.");

        internal static string SpokenState(bool? state) => state switch
        {
            true => "Checked",
            false => "Unchecked",
            null => "Mixed",
        };
    }
}

/// <summary>A disclosure with a spoken state and a toggle in the VoiceOver tree.</summary>
public sealed class RemoteExpander : Expander
{
    private ToggleButton? headerButton;

    /// <summary>Identifies the actionable disclosure, including headers bound to a card's identity.</summary>
    public static readonly StyledProperty<string?> HeaderAutomationIdProperty =
        AvaloniaProperty.Register<RemoteExpander, string?>(nameof(HeaderAutomationId));

    /// <summary>The identifier given to the disclosure's actionable accessibility element.</summary>
    public string? HeaderAutomationId
    {
        get => GetValue(HeaderAutomationIdProperty);
        set => SetValue(HeaderAutomationIdProperty, value);
    }

    /// <inheritdoc />
    protected override Type StyleKeyOverride => typeof(Expander);
    /// <inheritdoc />
    protected override AutomationPeer OnCreateAutomationPeer() => CreateBridgePeer(OperatingSystem.IsIOS());

    internal AutomationPeer CreateBridgePeer(bool voiceOver) => new DisclosurePeer(this, voiceOver);

    /// <inheritdoc />
    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        // Android already activates the expander peer. VoiceOver needs the template button's toggle provider.
        if (OperatingSystem.IsAndroid())
        {
            if (HeaderAutomationId is { } id) AutomationProperties.SetAutomationId(this, id);
            return;
        }
        headerButton = e.NameScope.Find<ToggleButton>("PART_HeaderSite") ??
            e.NameScope.Find<ToggleButton>("ExpanderHeader");
        if (headerButton is not null)
        {
            AutomationProperties.SetAccessibilityView(headerButton, AccessibilityView.Control);
            if (HeaderAutomationId is { } id) AutomationProperties.SetAutomationId(headerButton, id);
            UpdateHeaderName();
        }
    }

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == HeaderAutomationIdProperty &&
            (OperatingSystem.IsAndroid() ? this : (Control?)headerButton) is { } action)
            action.SetCurrentValue(AutomationProperties.AutomationIdProperty, HeaderAutomationId);
        if (change.Property == IsExpandedProperty || change.Property == HeaderProperty || change.Property == AutomationProperties.NameProperty)
        {
            UpdateHeaderName();
            if (ControlAutomationPeer.FromElement(this) is DisclosurePeer peer)
                peer.PublishNameChange();
        }
    }

    private void UpdateHeaderName()
    {
        if (headerButton is not { } header) return;
        string? oldName = AutomationProperties.GetName(header);
        string name = NameWithState(IsExpanded);
        if (oldName == name) return;

        AutomationProperties.SetName(header, name);
        // VoiceOver caches the label of the actionable toggle, which has its own peer.
        ControlAutomationPeer.FromElement(header)?.RaisePropertyChangedEvent(AutomationElementIdentifiers.NameProperty, oldName, name);
    }

    private string NameWithState(bool expanded)
    {
        string name = AutomationProperties.GetName(this) ?? Header as string ?? string.Empty;
        return name.Length == 0 ? State(expanded) : $"{name}, {State(expanded)}";
    }

    private static string State(bool expanded) => expanded ? "expanded" : "collapsed";

    private sealed class DisclosurePeer(RemoteExpander owner, bool voiceOver) : ExpanderAutomationPeer(owner), IExpandCollapseProvider, IInvokeProvider
    {
        private string publishedName = owner.NameWithState(owner.IsExpanded);

        protected override string GetClassNameCore() =>
            voiceOver ? nameof(Expander) : "android.widget.Button";

        protected override string GetNameCore() => owner.NameWithState(owner.IsExpanded);

        protected override string? GetHelpTextCore()
        {
            string? hint = base.GetHelpTextCore();
            return voiceOver ? hint : RemoteAndroidAutomation.NameWithHelp(GetName(), hint);
        }

        // Android exposes both expansion actions at once. A guarded click and the current spoken
        // state avoid TalkBack inferring a conflicting state from those actions.
        protected override object? GetProviderCore(Type providerType) =>
            !voiceOver && providerType == typeof(IExpandCollapseProvider) ? null : base.GetProviderCore(providerType);

        void IExpandCollapseProvider.Expand() => SetExpanded(true);
        void IExpandCollapseProvider.Collapse() => SetExpanded(false);
        void IInvokeProvider.Invoke() => SetExpanded(!owner.IsExpanded);

        private void SetExpanded(bool expanded)
        {
            if (owner.IsEffectivelyEnabled)
                owner.SetCurrentValue(IsExpandedProperty, expanded);
        }

        internal void PublishNameChange()
        {
            string name = GetName();
            if (publishedName == name) return;
            string oldName = publishedName;
            publishedName = name;
            // The Android bridge invalidates the outer disclosure's virtual node on this event.
            RaisePropertyChangedEvent(AutomationElementIdentifiers.NameProperty, oldName, name);
        }
    }
}

/// <summary>A picker that can be opened by screen readers that activate through the invoke pattern.</summary>
public sealed class RemoteComboBox : ComboBox
{
    private ScrollViewer? originatingViewport;
    private Vector originatingOffset;
    private bool nativePickerOpen;
    private bool restorePickerOrigin;

    /// <inheritdoc />
    protected override Type StyleKeyOverride => typeof(ComboBox);
    /// <inheritdoc />
    protected override AutomationPeer OnCreateAutomationPeer() => CreateBridgePeer(OperatingSystem.IsIOS());
    /// <inheritdoc />
    protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey) => new PickerItem();

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property == IsDropDownOpenProperty && change.GetNewValue<bool>())
        {
            originatingViewport = this.FindAncestorOfType<ScrollViewer>();
            originatingOffset = originatingViewport?.Offset ?? default;
            restorePickerOrigin = true;
        }

        base.OnPropertyChanged(change);
        if (change.Property == IsDropDownOpenProperty && !change.GetNewValue<bool>() && !nativePickerOpen)
            RestorePickerOrigin();
    }

    internal void OpenNativePicker()
    {
        nativePickerOpen = true;
        SetCurrentValue(IsDropDownOpenProperty, false);
    }

    internal void CloseNativePicker(bool restoreOrigin)
    {
        nativePickerOpen = false;
        if (restoreOrigin) RestorePickerOrigin();
        else SuppressPickerReturn();
    }

    internal void SuppressPickerReturn() => restorePickerOrigin = false;

    internal void DismissPickerForNavigation()
    {
        SuppressPickerReturn();
        SetCurrentValue(IsDropDownOpenProperty, false);
    }

    private void RestorePickerOrigin()
    {
        ScrollViewer? viewport = originatingViewport;
        Vector offset = originatingOffset;
        Dispatcher.UIThread.Post(() =>
        {
            if (!restorePickerOrigin || IsDropDownOpen || nativePickerOpen || !IsEffectivelyVisible || !IsEffectivelyEnabled ||
                TopLevel.GetTopLevel(this) is null)
                return;

            Focus();
            if (viewport is not null) viewport.Offset = offset;
            RemoteApp.FocusAccessibilityElement?.Invoke(this);
        }, DispatcherPriority.Loaded);
    }

    internal AutomationPeer CreateBridgePeer(bool voiceOver) =>
        voiceOver ? new PickerPeer(this) : new AndroidPickerPeer(this);

    private class GuardedPickerPeer(RemoteComboBox owner) : ComboBoxAutomationPeer(owner), IExpandCollapseProvider
    {
        void IExpandCollapseProvider.Expand() => SetOpen(true);
        void IExpandCollapseProvider.Collapse() => SetOpen(false);

        protected void SetOpen(bool open)
        {
            if (owner.IsEffectivelyEnabled)
                owner.SetCurrentValue(IsDropDownOpenProperty, open);
        }

        protected override void OwnerSelectionChanged(object? sender, SelectionModelSelectionChangedEventArgs e)
        {
            base.OwnerSelectionChanged(sender, e);
            // Both bridges refresh the picker value on this event.
            RaisePropertyChangedEvent(ValuePatternIdentifiers.ValueProperty, null, ((IValueProvider)this).Value);
        }
    }

    private sealed class AndroidPickerPeer(RemoteComboBox owner) : GuardedPickerPeer(owner), IInvokeProvider
    {
        protected override string GetClassNameCore() => "android.widget.Spinner";

        // Android advertises both expand and collapse regardless of the state. Expose click
        // instead, so TalkBack does not infer a conflicting state from those actions.
        protected override object? GetProviderCore(Type providerType) =>
            providerType == typeof(IExpandCollapseProvider) ? null : base.GetProviderCore(providerType);

        void IInvokeProvider.Invoke() => SetOpen(!Owner.IsDropDownOpen);

        protected override string GetHelpTextCore() => DescribePicker(Owner.IsDropDownOpen);

        protected override void OwnerPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            base.OwnerPropertyChanged(sender, e);
            if (e.Property == IsDropDownOpenProperty)
                RaisePropertyChangedEvent(AutomationElementIdentifiers.HelpTextProperty,
                    DescribePicker(e.GetOldValue<bool>()), GetHelpText());
        }

        private string DescribePicker(bool open)
        {
            // This becomes the content description and takes precedence over node text in TalkBack.
            // The selected item's peer may not be realized yet while the popup is opening.
            string? selected = ((IValueProvider)this).Value ?? Owner.SelectedItem?.ToString();
            string? hint = base.GetHelpTextCore()?.Trim().TrimEnd('.');
            string state = open ? "Picker expanded" : "Picker collapsed";
            return string.Join(". ", new[] { GetName(), selected, hint, state }
                .Where(part => !string.IsNullOrWhiteSpace(part))) + ".";
        }
    }

    private sealed class PickerPeer(RemoteComboBox owner) : GuardedPickerPeer(owner), IInvokeProvider
    {
        // VoiceOver activation dispatches Invoke, but does not call ExpandCollapse.
        void IInvokeProvider.Invoke() => SetOpen(!Owner.IsDropDownOpen);

        // The iOS bridge has a button trait and a spoken hint, but no picker trait or expanded state.
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Button;
        protected override string GetHelpTextCore() => HintWithState(Owner.IsDropDownOpen);

        protected override void OwnerPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            base.OwnerPropertyChanged(sender, e);
            if (e.Property == IsDropDownOpenProperty)
                RaisePropertyChangedEvent(AutomationElementIdentifiers.HelpTextProperty,
                    HintWithState(e.GetOldValue<bool>()), HintWithState(Owner.IsDropDownOpen));
        }

        private string HintWithState(bool open)
        {
            string state = open ? "Picker expanded." : "Picker collapsed.";
            string? hint = base.GetHelpTextCore();
            return string.IsNullOrWhiteSpace(hint) ? state : $"{hint.Trim().TrimEnd('.')}. {state}";
        }
    }

    private sealed class PickerItem : ComboBoxItem
    {
        protected override Type StyleKeyOverride => typeof(ComboBoxItem);
        protected override AutomationPeer OnCreateAutomationPeer() => new PickerItemPeer(this);

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (ControlAutomationPeer.FromElement(this) is not { } peer) return;
            if (change.Property == AutomationProperties.NameProperty)
                peer.RaisePropertyChangedEvent(AutomationElementIdentifiers.NameProperty, change.OldValue, peer.GetName());
            else if (change.Property == IsSelectedProperty && !OperatingSystem.IsIOS())
                RemoteAndroidAutomation.RefreshState(peer);
        }
    }

    private sealed class PickerItemPeer(PickerItem owner) : ListItemAutomationPeer(owner), ISelectionItemProvider
    {
        // VoiceOver selects through the automation peer without going through touch dismissal.
        void ISelectionItemProvider.Select()
        {
            if (!owner.IsEffectivelyEnabled) return;
            var picker = owner.Parent as RemoteComboBox;
            base.Select();
            if (picker is not null)
                picker.SetCurrentValue(IsDropDownOpenProperty, false);
        }
    }
}

/// <summary>An offered answer that VoiceOver identifies as part of the answer group.</summary>
public sealed class RemoteAnswerRadioButton : RadioButton
{
    /// <inheritdoc />
    protected override Type StyleKeyOverride => typeof(RadioButton);
    /// <inheritdoc />
    protected override AutomationPeer OnCreateAutomationPeer() => CreateBridgePeer(OperatingSystem.IsIOS());

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsCheckedProperty && !OperatingSystem.IsIOS() &&
            ControlAutomationPeer.FromElement(this) is { } peer)
            RemoteAndroidAutomation.RefreshState(peer);
    }

    internal AutomationPeer CreateBridgePeer(bool voiceOver) => new AnswerPeer(this, voiceOver);

    private sealed class AnswerPeer(RemoteAnswerRadioButton owner, bool voiceOver) : RadioButtonAutomationPeer(owner), ISelectionItemProvider, IToggleProvider
    {
        protected override string GetClassNameCore() =>
            voiceOver ? nameof(RadioButton) : "android.widget.RadioButton";

        // The iOS bridge maps RadioButton to Image. Button gives VoiceOver an actionable native trait
        // and the selection provider still supplies the Selected trait and handles activation.
        protected override AutomationControlType GetAutomationControlTypeCore() =>
            voiceOver ? AutomationControlType.Button : base.GetAutomationControlTypeCore();

        void ISelectionItemProvider.Select()
        {
            if (owner.IsEffectivelyEnabled)
                Select();
        }

        protected override string? GetHelpTextCore()
        {
            string? hint = base.GetHelpTextCore();
            return voiceOver ? hint : RemoteAndroidAutomation.NameWithHelp(GetName(), hint);
        }

        ToggleState IToggleProvider.ToggleState => owner.IsChecked switch
        {
            true => ToggleState.On,
            false => ToggleState.Off,
            null => ToggleState.Indeterminate,
        };

        void IToggleProvider.Toggle()
        {
            if (owner.IsEffectivelyEnabled)
                owner.OnClick();
        }

        protected override string GetNameCore()
        {
            string name = base.GetNameCore() ?? string.Empty;
            if (!voiceOver) return name;

            // The named group is an accessibility container on iOS, so include its name on each choice.
            GroupBox? group = owner.FindAncestorOfType<GroupBox>();
            return group is not null && AutomationProperties.GetName(group) is { Length: > 0 } groupName
                ? $"{groupName}, radio option, {name}"
                : $"Radio option, {name}";
        }
    }
}

internal static class RemoteAndroidAutomation
{
    // Avalonia puts HelpText in ContentDescription, which TalkBack reads before the node name.
    internal static string? NameWithHelp(string? name, string? help) =>
        !string.IsNullOrWhiteSpace(help) && name is { Length: > 0 } ? $"{name}. {help}" : help;

    internal static void RefreshState(AutomationPeer peer)
    {
        // Avalonia.Android invalidates the node for a name event. Its toggle and selection
        // providers only read their state when the node is populated.
        string? name = peer.GetName();
        peer.RaisePropertyChangedEvent(AutomationElementIdentifiers.NameProperty, name, name);
    }
}
