using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;
using WindowAnchor.Models;
using WindowAnchor.Services;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;

namespace WindowAnchor.UI;

/// <summary>
/// Displays an immutable restore plan and derives an approved copy when entries are disabled.
/// Matching and resource discovery never run in this window.
/// </summary>
internal sealed partial class RestorePlanPreviewDialog : FluentWindow
{
    private RestorePlan _workingPlan;
    private readonly IReadOnlyDictionary<string, string>? _monitorNames;
    private readonly Dictionary<int, CheckBox> _entryControls = new();
    private readonly Dictionary<int, StackPanel> _entryActionPanels = new();
    private readonly Dictionary<int, System.Windows.Controls.TextBlock> _entrySummaryLines = new();
    private readonly Dictionary<int, System.Windows.Controls.TextBlock> _entryOutcomeLabels = new();
    private readonly Dictionary<int, Border> _entryOutcomeBadges = new();
    private readonly Dictionary<int, Border> _entryCards = new();
    private readonly Dictionary<(int EntryIndex, long WindowHandle), RadioButton> _candidateControls = new();
    private readonly Dictionary<int, CheckBox> _rememberControls = new();
    private readonly bool _isWorkspaceSwitch;
    private readonly bool _isPreviewOnly;

    internal RestorePlan? ApprovedPlan { get; private set; }
    internal IReadOnlyList<WindowMatchHint> ApprovedMatchHints { get; private set; } =
        Array.Empty<WindowMatchHint>();

    internal RestorePlanPreviewDialog(
        RestorePlan previewPlan,
        bool isWorkspaceSwitch = false,
        IReadOnlyList<MonitorInfo>? monitors = null)
    {
        InitializeComponent();

        _workingPlan = previewPlan ?? throw new ArgumentNullException(nameof(previewPlan));
        _isWorkspaceSwitch = isWorkspaceSwitch;
        _isPreviewOnly = previewPlan.Mode == RestoreModeKind.PreviewOnly;
        _monitorNames = BuildMonitorNameMap(monitors);

        RestorePlanPreview preview = RestorePlanPreviewBuilder.Build(_workingPlan, _monitorNames);

        string operation = _isPreviewOnly ? "preview" : isWorkspaceSwitch ? "switch" : "restore";
        string variantLabel = string.IsNullOrWhiteSpace(previewPlan.LayoutVariantName)
            ? ""
            : $" ({previewPlan.LayoutVariantName})";
        string title = $"Review {operation}: {preview.WorkspaceName}{variantLabel}";
        Title = title;
        WindowTitleBar.Title = title;
        AutomationProperties.SetName(WindowTitleBar, $"{operation} plan preview for {preview.WorkspaceName}");

        HeadingText.Text = _isPreviewOnly
            ? "Preview workspace"
            : isWorkspaceSwitch
                ? "Review destination workspace"
                : "Review restore plan";
        SubtitleText.Text = _isPreviewOnly
            ? $"{ModeLabel(preview.Mode)} · {preview.Entries.Count} entries · no changes will be made."
            : isWorkspaceSwitch
                ? $"{ModeLabel(preview.Mode)} · {preview.Entries.Count} entries · uncheck any item to exclude it."
                : $"{ModeLabel(preview.Mode)} · {preview.Entries.Count} entries · uncheck any item to skip it.";

        if (!_isPreviewOnly && (isWorkspaceSwitch || preview.DestructiveActionCount > 0))
        {
            CautionNoticeText.Text = isWorkspaceSwitch
                ? "Switching asks unrelated open windows to close; apps with unsaved work can prompt you to save."
                : preview.DestructiveSummary;
            CautionNotice.Visibility = Visibility.Visible;
            AutomationProperties.SetName(CautionNotice, CautionNoticeText.Text);
        }

        if (preview.BlockingErrorCount > 0)
            BlockingNotice.Visibility = Visibility.Visible;

        CancelButton.Visibility = _isPreviewOnly ? Visibility.Collapsed : Visibility.Visible;
        RestoreButton.Content = _isPreviewOnly
            ? "Close preview"
            : isWorkspaceSwitch ? "Switch to selected" : "Restore selected";
        AutomationProperties.SetName(
            RestoreButton,
            _isPreviewOnly
                ? "Close preview"
                : isWorkspaceSwitch
                    ? "Approve plan and switch to selected entries"
                    : "Approve plan and restore selected entries");

        int tabIndex = 0;
        foreach (RestorePlanPreviewEntry entry in preview.Entries)
            EntryPanel.Children.Add(BuildEntryCard(entry, tabIndex++));
        CancelButton.TabIndex = tabIndex++;
        RestoreButton.TabIndex = tabIndex;

        RefreshApprovalState();
        Loaded += (_, _) =>
            _entryControls.Values.FirstOrDefault(control => control.IsEnabled)?.Focus();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        ApprovedPlan = null;
        DialogResult = false;
    }

    private void OnRestoreClick(object sender, RoutedEventArgs e)
    {
        if (_isPreviewOnly)
        {
            ApprovedPlan = null;
            DialogResult = false;
            return;
        }

        ApprovedPlan = DeriveCurrentPlan();
        if (!ApprovedPlan.CanExecute || ApprovedPlan.Actions.Count == 0)
            return;

        ApprovedMatchHints = _rememberControls
            .Where(item => item.Value.IsChecked == true)
            .Select(item => ApprovedPlan.Entries.Single(entry => entry.EntryIndex == item.Key))
            .Where(entry => entry.SelectedMatch is { CanRememberChoice: true, IdentityHint: not null })
            .Select(entry => new WindowMatchHint
            {
                WorkspaceId = ApprovedPlan.WorkspaceId,
                EntryId = entry.EntryId,
                Identity = entry.SelectedMatch!.IdentityHint!
            })
            .ToArray();
        DialogResult = true;
    }

    private Border BuildEntryCard(RestorePlanPreviewEntry entry, int tabIndex)
    {
        var card = new Border
        {
            BorderBrush = CardBorderBrush(entry),
            BorderThickness = new Thickness(entry.IsBlocking ? 1.5 : 1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 10, 12, 8),
            Margin = new Thickness(0, 0, 0, 6),
            Background = Brush("CardBackgroundFillColorDefaultBrush", Brushes.White)
        };
        _entryCards[entry.EntryIndex] = card;

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var checkBox = new CheckBox
        {
            IsChecked = entry.IsInitiallyEnabled,
            IsEnabled = entry.Outcome is not (RestorePreviewOutcomeKind.Skipped or
                RestorePreviewOutcomeKind.Cancelled),
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 1, 10, 0),
            TabIndex = tabIndex,
            Tag = entry.EntryIndex
        };
        AutomationProperties.SetName(checkBox, $"Include {entry.DisplayName}");
        AutomationProperties.SetHelpText(checkBox, entry.AccessibilityLabel);
        checkBox.Checked += (_, _) => RefreshApprovalState();
        checkBox.Unchecked += (_, _) => RefreshApprovalState();
        _entryControls[entry.EntryIndex] = checkBox;
        row.Children.Add(checkBox);

        var body = new StackPanel();

        // Line 1: Title + concise outcome badge
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        header.Children.Add(new System.Windows.Controls.TextBlock
        {
            Text = entry.DisplayName,
            FontWeight = FontWeights.SemiBold,
            FontSize = 13,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Brush("TextFillColorPrimaryBrush", Brushes.Black)
        });

        var outcomeText = new System.Windows.Controls.TextBlock
        {
            Text = entry.OutcomeLabel,
            FontSize = 11,
            FontWeight = FontWeights.Medium,
            Foreground = OutcomeBrush(entry.Outcome)
        };
        AutomationProperties.SetName(outcomeText, $"Outcome: {entry.OutcomeLabel}");
        _entryOutcomeLabels[entry.EntryIndex] = outcomeText;

        var outcomeBadge = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(7, 2, 7, 2),
            Margin = new Thickness(12, 0, 0, 0),
            Background = Brush("SubtleFillColorSecondaryBrush", Brushes.Transparent),
            VerticalAlignment = VerticalAlignment.Center,
            Child = outcomeText
        };
        _entryOutcomeBadges[entry.EntryIndex] = outcomeBadge;
        Grid.SetColumn(outcomeBadge, 1);
        header.Children.Add(outcomeBadge);
        body.Children.Add(header);

        // Line 2: Compact monitor + primary action summary
        var summaryLine = new System.Windows.Controls.TextBlock
        {
            FontSize = 11,
            Margin = new Thickness(0, 2, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = Brush("TextFillColorSecondaryBrush", Brushes.DimGray)
        };
        _entrySummaryLines[entry.EntryIndex] = summaryLine;
        body.Children.Add(summaryLine);

        // Inline picker only when ambiguous
        if (entry.Outcome == RestorePreviewOutcomeKind.Ambiguous && entry.Candidates.Count > 0)
            body.Children.Add(BuildAmbiguousCandidatePicker(entry));

        // Collapsible technical details
        var actionPanel = new StackPanel { Margin = new Thickness(0, 6, 0, 2) };
        _entryActionPanels[entry.EntryIndex] = actionPanel;

        var detailsExpander = new Expander
        {
            Header = new System.Windows.Controls.TextBlock
            {
                Text = "Details",
                FontSize = 11,
                Foreground = Brush("TextFillColorTertiaryBrush", Brushes.Gray)
            },
            IsExpanded = entry.IsBlocking,
            Margin = new Thickness(0, 4, 0, 0),
            Padding = new Thickness(0),
            Content = actionPanel
        };
        body.Children.Add(detailsExpander);

        Grid.SetColumn(body, 1);
        row.Children.Add(body);
        card.Child = row;
        AutomationProperties.SetName(card, entry.AccessibilityLabel);
        return card;
    }

    private FrameworkElement BuildAmbiguousCandidatePicker(RestorePlanPreviewEntry entry)
    {
        var panel = new StackPanel
        {
            Margin = new Thickness(0, 8, 0, 4)
        };
        panel.Children.Add(new System.Windows.Controls.TextBlock
        {
            Text = "Choose the matching window:",
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brush("TextFillColorSecondaryBrush", Brushes.DimGray),
            Margin = new Thickness(0, 0, 0, 4)
        });

        foreach (RestorePlanPreviewCandidate candidate in entry.Candidates)
        {
            bool usedByAnother = _workingPlan.Entries.Any(item =>
                item.EntryIndex != entry.EntryIndex &&
                item.SelectedMatch?.WindowHandle == candidate.WindowHandle);

            var content = new StackPanel();
            content.Children.Add(new System.Windows.Controls.TextBlock
            {
                Text = candidate.DisplayTitle,
                FontSize = 12,
                FontWeight = FontWeights.Medium,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = Brush("TextFillColorPrimaryBrush", Brushes.Black)
            });
            string subtitle = string.Join(
                " · ",
                new[] { candidate.ConfidenceLabel }.Concat(candidate.Reasons.Take(2)));
            content.Children.Add(new System.Windows.Controls.TextBlock
            {
                Text = subtitle,
                FontSize = 10,
                TextWrapping = TextWrapping.Wrap,
                Foreground = Brush("TextFillColorTertiaryBrush", Brushes.Gray),
                ToolTip = $"{candidate.IdentityLabel} · {candidate.ScoreLabel}"
            });

            var radio = new RadioButton
            {
                GroupName = $"restore-match-{entry.EntryIndex}",
                Content = content,
                IsChecked = candidate.IsSelected,
                IsEnabled = !usedByAnother,
                Margin = new Thickness(0, 2, 0, 3),
                Tag = candidate.WindowHandle
            };
            AutomationProperties.SetName(
                radio,
                $"Select {candidate.DisplayTitle}. {candidate.ConfidenceLabel}. {string.Join(" ", candidate.Reasons)}");
            radio.Checked += (_, _) => SelectCandidate(entry.EntryIndex, candidate);
            _candidateControls[(entry.EntryIndex, candidate.WindowHandle)] = radio;
            panel.Children.Add(radio);
        }

        bool anyPersistable = entry.Candidates.Any(candidate => candidate.CanRememberChoice);
        var remember = new CheckBox
        {
            Content = "Remember this choice for this workspace entry",
            IsEnabled = false,
            Margin = new Thickness(23, 2, 0, 0),
            FontSize = 11,
            ToolTip = anyPersistable
                ? "Uses stable workspace/entry IDs and composite app identity; HWND and PID are never saved."
                : "These candidates lack distinct stable identities, so this choice cannot be remembered safely."
        };
        AutomationProperties.SetName(remember, "Remember the selected window match");
        _rememberControls[entry.EntryIndex] = remember;
        panel.Children.Add(remember);
        return panel;
    }

    private void SelectCandidate(int entryIndex, RestorePlanPreviewCandidate candidate)
    {
        try
        {
            _workingPlan = RestorePlanner.ResolveAmbiguousMatch(
                _workingPlan,
                entryIndex,
                candidate.WindowHandle);
            if (_rememberControls.TryGetValue(entryIndex, out CheckBox? remember))
            {
                remember.IsEnabled = candidate.CanRememberChoice;
                if (!candidate.CanRememberChoice)
                    remember.IsChecked = false;
            }
            RefreshApprovalState();
        }
        catch (InvalidOperationException)
        {
            if (_candidateControls.TryGetValue((entryIndex, candidate.WindowHandle), out RadioButton? radio))
                radio.IsChecked = false;
        }
    }

    private void RefreshApprovalState()
    {
        if (RestoreButton is null || SelectionSummaryText is null || BlockingNotice is null)
            return;

        RestorePlan approved = DeriveCurrentPlan();
        int selected = approved.Entries.Count(entry =>
            entry.Outcome is not (RestorePlanEntryOutcome.Excluded or RestorePlanEntryOutcome.Cancelled));
        int blockers = approved.BlockingErrors.Count;

        SelectionSummaryText.Text = _isPreviewOnly
            ? $"{approved.Entries.Count} entries · preview only"
            : blockers > 0
                ? $"{selected} selected · {blockers} blocking error{(blockers == 1 ? "" : "s")}"
                : $"{selected} selected · ready to {(_isWorkspaceSwitch ? "switch" : "restore")}";

        BlockingNotice.Visibility = blockers > 0 ? Visibility.Visible : Visibility.Collapsed;
        RestoreButton.IsEnabled = _isPreviewOnly ||
            (approved.CanExecute && approved.Actions.Count > 0);

        foreach (((int entryIndex, long handle), RadioButton radio) in _candidateControls)
        {
            RestorePlanEntry? entry = _workingPlan.Entries.SingleOrDefault(item =>
                item.EntryIndex == entryIndex);
            radio.IsChecked = entry?.SelectedMatch?.WindowHandle == handle;
            radio.IsEnabled = !_workingPlan.Entries.Any(item =>
                item.EntryIndex != entryIndex &&
                item.SelectedMatch?.WindowHandle == handle &&
                !_workingPlan.DisabledEntryIndexes.Contains(item.EntryIndex));
        }

        RestorePlanPreview projection = RestorePlanPreviewBuilder.Build(approved, _monitorNames);
        RenderEntryActions(projection);
        RenderGlobalActions(projection);
    }

    private void RenderEntryActions(RestorePlanPreview projection)
    {
        foreach (RestorePlanPreviewEntry entry in projection.Entries)
        {
            if (!_entryActionPanels.TryGetValue(entry.EntryIndex, out StackPanel? panel))
                continue;

            if (_entryOutcomeLabels.TryGetValue(entry.EntryIndex, out System.Windows.Controls.TextBlock? outcome))
            {
                outcome.Text = entry.OutcomeLabel;
                outcome.Foreground = OutcomeBrush(entry.Outcome);
                AutomationProperties.SetName(outcome, $"Outcome: {entry.OutcomeLabel}");
            }

            if (_entryCards.TryGetValue(entry.EntryIndex, out Border? card))
            {
                card.BorderBrush = CardBorderBrush(entry);
                card.BorderThickness = new Thickness(entry.IsBlocking ? 1.5 : 1);
            }

            if (_entrySummaryLines.TryGetValue(entry.EntryIndex, out System.Windows.Controls.TextBlock? summary))
            {
                string firstAction = entry.Outcome == RestorePreviewOutcomeKind.Ambiguous
                    ? "Select a window below"
                    : entry.Actions.Count > 0 ? entry.Actions[0].Label : "";
                summary.Text = string.IsNullOrWhiteSpace(firstAction)
                    ? entry.TargetLabel
                    : $"{entry.TargetLabel} · {firstAction}";
            }

            panel.Children.Clear();
            panel.Children.Add(new System.Windows.Controls.TextBlock
            {
                Text = entry.Explanation,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 11,
                Margin = new Thickness(0, 0, 0, 4),
                Foreground = Brush("TextFillColorSecondaryBrush", Brushes.DimGray)
            });

            if (!string.IsNullOrWhiteSpace(entry.TechnicalTargetLabel) &&
                !string.Equals(entry.TechnicalTargetLabel, entry.TargetLabel, StringComparison.Ordinal))
            {
                panel.Children.Add(new System.Windows.Controls.TextBlock
                {
                    Text = $"Target: {entry.TechnicalTargetLabel}",
                    FontSize = 10,
                    Margin = new Thickness(0, 0, 0, 3),
                    Foreground = Brush("TextFillColorTertiaryBrush", Brushes.Gray)
                });
            }

            panel.Children.Add(new System.Windows.Controls.TextBlock
            {
                Text = $"Policy: {entry.PolicyLabel}",
                FontSize = 10,
                Margin = new Thickness(0, 0, 0, 4),
                Foreground = Brush("TextFillColorTertiaryBrush", Brushes.Gray)
            });

            foreach (RestorePlanPreviewAction action in entry.Actions)
            {
                panel.Children.Add(new System.Windows.Controls.TextBlock
                {
                    Text = $"• {action.Label} — {action.Explanation}",
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 11,
                    Foreground = action.IsDestructive
                        ? Brush("SystemFillColorCautionBrush", Brushes.DarkOrange)
                        : Brush("TextFillColorSecondaryBrush", Brushes.DimGray),
                    FontWeight = action.IsDestructive ? FontWeights.SemiBold : FontWeights.Normal
                });
            }

            foreach (string warning in entry.Warnings)
                panel.Children.Add(IssueText($"Warning: {warning}", isBlocking: false));
            foreach (string error in entry.BlockingErrors)
                panel.Children.Add(IssueText($"Blocking: {error}", isBlocking: true));
        }
    }

    private void RenderGlobalActions(RestorePlanPreview projection)
    {
        GlobalActionsPanel.Children.Clear();
        foreach (RestorePlanPreviewAction action in projection.GlobalActions)
        {
            var text = new System.Windows.Controls.TextBlock
            {
                Text = $"Workspace action · {action.Label}",
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12,
                FontWeight = action.IsDestructive ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = action.IsDestructive
                    ? Brush("SystemFillColorCautionBrush", Brushes.DarkOrange)
                    : Brush("TextFillColorSecondaryBrush", Brushes.DimGray)
            };
            AutomationProperties.SetName(text, $"Workspace action. {action.Label}. {action.Explanation}");
            GlobalActionsPanel.Children.Add(text);
        }
    }

    private RestorePlan DeriveCurrentPlan()
    {
        int[] disabled = _entryControls
            .Where(item => item.Value.IsEnabled && item.Value.IsChecked != true)
            .Select(item => item.Key)
            .ToArray();
        return RestorePlanner.DeriveApprovedPlan(_workingPlan, disabled);
    }

    private static IReadOnlyDictionary<string, string>? BuildMonitorNameMap(IReadOnlyList<MonitorInfo>? monitors)
    {
        if (monitors is null || monitors.Count == 0)
            return null;
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (MonitorInfo monitor in monitors)
        {
            if (!string.IsNullOrWhiteSpace(monitor.MonitorId) &&
                !string.IsNullOrWhiteSpace(monitor.FriendlyName))
            {
                map[monitor.MonitorId] = monitor.FriendlyName;
            }
        }
        return map.Count > 0 ? map : null;
    }

    private static Brush CardBorderBrush(RestorePlanPreviewEntry entry) =>
        entry.IsBlocking
            ? Brush("SystemFillColorCriticalBrush", Brushes.Firebrick)
            : entry.Outcome == RestorePreviewOutcomeKind.Ambiguous
                ? Brush("SystemFillColorCautionBrush", Brushes.DarkOrange)
                : Brush("CardStrokeColorDefaultBrush", Brushes.LightGray);

    private static System.Windows.Controls.TextBlock IssueText(string text, bool isBlocking) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        FontSize = 11,
        Margin = new Thickness(0, 3, 0, 0),
        FontWeight = isBlocking ? FontWeights.SemiBold : FontWeights.Normal,
        Foreground = isBlocking
            ? Brush("SystemFillColorCriticalBrush", Brushes.Firebrick)
            : Brush("SystemFillColorCautionBrush", Brushes.DarkOrange)
    };

    private static Brush OutcomeBrush(RestorePreviewOutcomeKind outcome) => outcome switch
    {
        RestorePreviewOutcomeKind.Missing =>
            Brush("SystemFillColorCriticalBrush", Brushes.Firebrick),
        RestorePreviewOutcomeKind.Ambiguous or RestorePreviewOutcomeKind.Adapted =>
            Brush("SystemFillColorCautionBrush", Brushes.DarkOrange),
        RestorePreviewOutcomeKind.Exact =>
            Brush("SystemFillColorSuccessBrush", Brushes.SeaGreen),
        _ => Brush("TextFillColorSecondaryBrush", Brushes.DimGray)
    };

    private static Brush Brush(string resourceKey, Brush fallback) =>
        Application.Current?.Resources.Contains(resourceKey) == true
            ? Application.Current.Resources[resourceKey] as Brush ?? fallback
            : fallback;

    private static string ModeLabel(RestoreModeKind mode) => mode switch
    {
        RestoreModeKind.Resume => "Resume",
        RestoreModeKind.Repair => "Repair",
        RestoreModeKind.MoveExisting => "Move existing",
        RestoreModeKind.LaunchFresh => "Launch fresh",
        RestoreModeKind.ExactSwitch => "Exact switch",
        RestoreModeKind.PreviewOnly => "Preview only",
        RestoreModeKind.Selective => "Selective restore",
        RestoreModeKind.AlignAndMinimize => "Align and minimize others",
        _ => mode.ToString()
    };
}
