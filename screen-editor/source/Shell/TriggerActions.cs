using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace JungleScreen;

internal partial class AtlasWindow
{
    // Keep an independent draft. Selecting a different action never edits the live rule.
    private readonly List<StudioTriggerAction> draftActions = new();
    private int actionIndex;
    private TextBlock? selectedActionLabel;

    private void ReadAction()
    {
        if (draftActions.Count == 0 || TriggerTarget.SelectedValue is not string target) return;
        var current = new StudioTriggerAction(ChosenAction, target,
            ChosenAction == "layer" ? (int)TriggerValue.Value : 100);
        draftActions[actionIndex] = current;
        if (selectedActionLabel != null) selectedActionLabel.Text = ActionLabel(current);
    }

    private void AddTriggerActionClick(object sender, RoutedEventArgs e)
    {
        if (draftActions.Count >= TriggerRules.MaxActions) return;
        // Suggest an unused target so the new row is immediately usable.
        bool Free(string target) => !draftActions.Any(a => a.Target == target);
        var next = Free("load") ? new StudioTriggerAction("hide", "load") :
            Free("waterLevel") ? new StudioTriggerAction("layer", "waterLevel", 80) :
            Free("lighting") ? new StudioTriggerAction("layer", "lighting", 60) :
            new StudioTriggerAction("layer", TriggerParameters.First(t => Free(t.Key)).Key, 75);
        draftActions.Add(next);
        SelectTriggerAction(draftActions.Count - 1);
    }

    private void RemoveAction(int index)
    {
        if (draftActions.Count <= 1) return;
        draftActions.RemoveAt(index);
        SelectTriggerAction(index < actionIndex ? actionIndex - 1 : Math.Min(actionIndex, draftActions.Count - 1));
    }

    private void SelectTriggerAction(int index)
    {
        actionIndex = index;
        var action = draftActions[index];
        bool wasFilling = fillingTrigger;
        fillingTrigger = true;
        TriggerAction.SelectedValue = action.Action;
        SetTriggerTargets(action.Target);
        TriggerValue.Value = action.Percent;
        fillingTrigger = wasFilling;
        DrawActionRows();
        if (wasFilling) return;
        DescribeTrigger();
        // Only the list scrolls for long rules. Keep the two selectors in view.
        TriggerTarget.BringIntoView();
    }

    private void DrawActionRows()
    {
        TriggerActionRows.Children.Clear();
        selectedActionLabel = null;
        int count = draftActions.Count;
        AddTriggerAction.IsEnabled = count < TriggerRules.MaxActions;
        AddTriggerAction.ToolTip = count < TriggerRules.MaxActions
            ? "Добавить действие для того же события" : $"До {TriggerRules.MaxActions} действий в триггере.";
        ToolTipService.SetShowOnDisabled(AddTriggerAction, true);
        ActionHeading.Text = count == 1 ? "Действие" : $"Действия · {count}";
        ActionScroll.Visibility = count > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (count < 2) return;
        for (int i = 0; i < count; i++)
        {
            int position = i;
            bool selected = i == actionIndex;
            var row = new DockPanel { Margin = new Thickness(0,0,0,5) };
            string title = ActionLabel(draftActions[i]);
            var remove = MakeButton($"Удалить действие {i + 1}", () => RemoveAction(position), Glyph("X", 14));
            remove.ToolTip = "Удалить действие";
            remove.Width = 32;
            remove.Padding = new Thickness(0);
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            var caption = new DockPanel();
            var number = Label($"{i + 1}", 12, selected ? Dark : Lilac);
            number.HorizontalAlignment = HorizontalAlignment.Center;
            caption.Children.Add(new Border { Background = selected ? Rust : Paint("#353443"),
                Width = 21, Height = 21, CornerRadius = new CornerRadius(7), Child = number,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0,0,9,0) });
            var text = Label(title, 13, selected ? Ink : Muted);
            text.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
            caption.Children.Add(text);
            var choose = MakeButton($"Изменить действие {i + 1}", () => SelectTriggerAction(position), caption);
            choose.Padding = new Thickness(7,5,7,5);
            choose.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            choose.Background = selected ? Paint("#332E47") : Paint("#191C22");
            choose.BorderBrush = selected ? Rust : Paint("#3A3D45");
            choose.BorderThickness = new Thickness(1);
            AutomationProperties.SetItemStatus(choose, selected ? "Выбрано" : "");
            row.Children.Add(choose);
            TriggerActionRows.Children.Add(row);
            if (selected) selectedActionLabel = text;
        }
        ActionScroll.UpdateLayout();
        if (TriggerActionRows.Children[actionIndex] is FrameworkElement current)
        {
            double y = current.TranslatePoint(new Point(), TriggerActionRows).Y;
            if (y < ActionScroll.VerticalOffset) ActionScroll.ScrollToVerticalOffset(y);
            else if (y + current.ActualHeight > ActionScroll.VerticalOffset + ActionScroll.ViewportHeight)
                ActionScroll.ScrollToVerticalOffset(y + current.ActualHeight - ActionScroll.ViewportHeight);
        }
    }
}
