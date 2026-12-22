using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Randomizer;

public partial class MainWindow
{
    private readonly DispatcherTimer saveDelay = new() { Interval = TimeSpan.FromMilliseconds(270) };
    private readonly List<Button> keyButtons = [];
    private int assigning = -1;

    private void ApplyPreferences()
    {
        loading = true;
        var p = preferences;
        int savedKind = p.KindIndex ?? (p.Count > 1 ? 1 : 0);
        KindBox.SelectedIndex = savedKind == 7 ? (p.Count > 1 ? 1 : 0) : Math.Clamp(savedKind, 0, 6);
        ParticipantInput.Text = p.Participant;
        TeamCountBox.Text = p.TeamCount.ToString();
        Array.Fill(teamNameValues, string.Empty);
        Array.Copy(p.TeamNames ?? [], teamNameValues, Math.Min((p.TeamNames ?? []).Length, teamNameValues.Length));
        FromBox.Text = p.From.ToString();
        ToBox.Text = p.To.ToString();
        CountBox.Text = p.Count.ToString();
        Nudge.Text = appearance.NudgeStep.ToString();
        DurationBox.Text = p.Seconds.ToString();
        CountdownBox.Text = p.CountdownSeconds.ToString();
        NoRepeatsBox.IsChecked = p.NoRepeats;
        UseCountdown.IsChecked = p.Countdown;
        ModeBox.SelectedIndex = p.Timed ? 0 : 1;
        AnimationBox.SelectedItem = p.Animation;
        TextSpeedSlider.Value = p.TextSpeed;
        TextSpeedValue.Text = $"{p.TextSpeed}/с";
        LayoutBox.SelectedIndex = p.Grid ? 1 : 0;
        RestoreLast.IsChecked = p.Restore;
        OpenOnLaunch.IsChecked = p.AutoOpen;
        IntroOnOpen.IsChecked = p.IntroOnOpen;
        HidePointer.IsChecked = p.HideCursor;
        StayAwake.IsChecked = p.PreventSleep;
        Celebrate.IsChecked = p.Celebrate;
        Frame.GridLayout = p.Grid;
        Frame.Celebration = p.Celebrate;
        Frame.Digits = Math.Max(1, p.To.ToString().Length);
        Frame.Count = p.Count;
        Frame.Animation = p.Animation;
        Frame.TextSpeed = p.TextSpeed;
        ShowPhotoNamesBox.IsChecked = p.ShowPhotoNames;
        Frame.ShowPhotoNames = p.ShowPhotoNames;
        loading = false;
        lastKindIndex = -1;
        KindChanged(KindBox, null!);
        RebuildTeamNameFields();
        CancelAssignment();
    }

    private void OptionsChanged()
    {
        if (loading || closing) return;
        if (KindBox.SelectedIndex < 2 && CountBox.Value is >= 1 and <= 100)
        {
            var index = CountBox.Value == 1 ? 0 : 1;
            if (KindBox.SelectedIndex != index) { changingKind = true; KindBox.SelectedIndex = index; changingKind = false; }
        }
        if (Nudge.Value is >= 1 and <= 100 && Nudge.Value != appearance.NudgeStep)
            appearance.NudgeStep = Nudge.Value;
        if (CanEdit)
        {
            Frame.Animation = (string)AnimationBox.SelectedItem;
            Frame.TextSpeed = (int)Math.Round(TextSpeedSlider.Value);
            Frame.GridLayout = LayoutBox.SelectedIndex == 1;
            if (state == Live.Ready)
            {
                Frame.Digits = Math.Max(1, ToBox.Value.ToString().Length);
                Frame.Count = CountBox.Value;
            }
        }
        if (Celebrate.IsChecked != true) Frame.Celebration = false;
        Frame.ShowPhotoNames = ShowPhotoNamesBox.IsChecked == true;
        UpdateOutputOptions();
        UpdateControls();
        ScheduleSave();
    }

    private void ScheduleSave()
    {
        NoteProjectOptionsPending();
        saveDelay.Stop();
        saveDelay.Start();
        SavedLabel.Text = "Сохранение…";
    }

    private bool SavePreferences()
    {
        saveDelay.Stop();
        var p = preferences;
        // Test draw options are transient. Hardware and application preferences still persist.
        var valid = practice || CaptureDrawPreferences(p);
        if (Nudge.Value is < 1 or > 100) valid = false;
        p.Restore = RestoreLast.IsChecked == true;
        p.AutoOpen = OpenOnLaunch.IsChecked == true;
        p.IntroOnOpen = IntroOnOpen.IsChecked == true;
        p.HideCursor = HidePointer.IsChecked == true;
        p.PreventSleep = StayAwake.IsChecked == true;
        p.Celebrate = Celebrate.IsChecked == true;
        p.ShowPhotoNames = ShowPhotoNamesBox.IsChecked == true;
        Frame.ShowPhotoNames = p.ShowPhotoNames;
        if (!practice)
        {
            p.TextSpeed = Math.Clamp((int)Math.Round(TextSpeedSlider.Value), 1, 12);
            var selectedKind = Math.Clamp(KindBox.SelectedIndex, 0, 6);
            if (selectedKind < 2 || CurrentEntryTextValid(selectedKind))
            {
                p.KindIndex = selectedKind;
                if (selectedKind >= 2) p.EntriesByKind[selectedKind.ToString()] = selectedKind == 3
                    ? string.Join("\n", photoEntries.Select(x => x.Label + "\t" + x.ImagePath)) : EntriesInput.Text;
                p.Participant = ParticipantInput.Text;
                if (TeamCountBox.Value is >= 2 and <= 10) p.TeamCount = TeamCountBox.Value;
                CaptureTeamNames();
                p.TeamNames = teamNameValues.ToArray();
            }
            else valid = false;
        }
        return WritePreferences(p, valid);
    }

    private void TeamCountChanged()
    {
        CaptureTeamNames();
        RebuildTeamNameFields();
        OptionsChanged();
    }

    private void CaptureTeamNames()
    {
        if (rebuildingTeamNames) return;
        for (int i = 0; i < teamNameBoxes.Count && i < teamNameValues.Length; i++)
            teamNameValues[i] = teamNameBoxes[i].Text.Trim();
    }

    private void RebuildTeamNameFields()
    {
        rebuildingTeamNames = true;
        TeamNamesPanel.Children.Clear(); teamNameBoxes.Clear();
        int count = Math.Clamp(TeamCountBox.Value, 2, 10);
        for (int i = 0; i < count; i++)
        {
            int index = i;
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2), LastChildFill = true };
            var label = new TextBlock { Text = $"Команда {i + 1}", Width = 100, VerticalAlignment = VerticalAlignment.Center, FontSize = 15 };
            var input = new TextBox { Text = teamNameValues[i] ?? "", MaxLength = 32, Height = 30, FontSize = 15, Padding = new Thickness(7, 3, 7, 3), ToolTip = "Необязательно, до 32 символов" };
            input.TextChanged += (_, _) =>
            {
                teamNameValues[index] = input.Text.Trim();
                if (!loading) { UpdateControls(); ScheduleSave(); }
            };
            teamNameBoxes.Add(input);
            DockPanel.SetDock(label, Dock.Left); row.Children.Add(label); row.Children.Add(input);
            TeamNamesPanel.Children.Add(row);
        }
        rebuildingTeamNames = false;
    }

    private bool CaptureDrawPreferences(Preferences p)
    {
        bool valid = FromBox.Value >= 0 && ToBox.Value >= FromBox.Value && ToBox.Value <= 999999999;
        if (valid) { p.From = FromBox.Value; p.To = ToBox.Value; }
        if (CountBox.Value is >= 1 and <= 100) p.Count = CountBox.Value; else valid = false;
        if (ToBox.Value >= 0) p.Digits = Math.Max(1, ToBox.Value.ToString().Length);
        if (DurationBox.Value is >= 1 and <= 86400) p.Seconds = DurationBox.Value;
        else if (ModeBox.SelectedIndex == 0) valid = false;
        if (CountdownBox.Value is >= 1 and <= 3600) p.CountdownSeconds = CountdownBox.Value;
        else if (UseCountdown.IsChecked == true) valid = false;
        p.Countdown = UseCountdown.IsChecked == true;
        p.Timed = ModeBox.SelectedIndex == 0;
        p.NoRepeats = NoRepeatsBox.IsChecked == true;
        if (IsTextKind(KindBox.SelectedIndex)) p.TextAnimation = (string)AnimationBox.SelectedItem;
        else p.Animation = (string)AnimationBox.SelectedItem;
        p.Grid = LayoutBox.SelectedIndex == 1;
        return valid;
    }

    private bool WritePreferences(Preferences p, bool valid)
    {
        try
        {
            if (p.Save(preferencesPath, includeDisplay: projectSession == null)) NoteProjectChanged();
            CompleteProjectOptions();
            if (machinePath != null)
            {
                try { DisplayPreferences.From(p).Save(Path.Combine(machinePath, "display.json")); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Report($"Параметры экрана этого компьютера не сохранены. {ex.Message}");
                }
            }
            SavedLabel.Foreground = ColorOf(valid ? "AccentBrush" : "AmberBrush");
            SavedLabel.Text = valid ? "✓   Настройки сохранены" : "Проверьте значения. Сохранены только допустимые настройки.";
            return true;
        }
        catch (Exception ex)
        {
            SavedLabel.Foreground = ColorOf("AmberBrush");
            SavedLabel.Text = "Не удалось записать настройки";
            Report($"Настройки не сохранены. Проверьте доступ к Data. {ex.Message}");
            return false;
        }
    }

    private void BrowseData(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(dataPath) { UseShellExecute = true }); }
        catch (Exception ex) { Report($"Не удалось открыть папку. {ex.Message}"); }
    }

    private void RestoreOptions(object sender, RoutedEventArgs e)
    {
        if (!CanEdit || !Dialog.Show(this, "Восстановление настроек",
            "Загрузить предыдущие настройки пульта? Текущие параметры останутся в резервной копии. История не изменится.", "Восстановить")) return;
        try
        {
            var next = Preferences.Read(preferencesPath + ".bak");
            if (projectSession != null) DisplayPreferences.From(preferences).Apply(next);
            if (next.Save(preferencesPath, includeDisplay: projectSession == null)) NoteProjectChanged();
            preferences = next;
            CloseScreen();
            ApplyPreferences();
            RestoreWinner();
            RefreshScreens();
            UpdateControls();
            SavePreferences();
        }
        catch (Exception ex) { Report($"Не удалось восстановить настройки. {ex.Message}"); }
    }

    private void InitKeys()
    {
        string[] labels = ["Старт, отмена отсчёта и стоп", "Заставка", "Чёрный экран", "Экран зрителей", "Повторить показ"];
        foreach (var label in labels)
        {
            var row = new DockPanel { Margin = new Thickness(0, 7, 0, 7) };
            var key = new Button { Width = 235 };
            key.Click += (_, _) =>
            {
                CancelAssignment();
                assigning = keyButtons.IndexOf(key);
                key.Content = "Нажмите клавишу…";
                key.Foreground = ColorOf("AccentBrush");
            };
            keyButtons.Add(key);
            DockPanel.SetDock(key, Dock.Right);
            row.Children.Add(key);
            row.Children.Add(new TextBlock { Text = label });
            BindingsPanel.Children.Add(row);
        }
        Deactivated += (_, _) => CancelAssignment();
    }

    private void DefaultKeys(object sender, RoutedEventArgs e)
    {
        preferences.Keys = Preferences.DefaultKeys();
        CancelAssignment();
        ScheduleSave();
    }

    private void CancelAssignment()
    {
        assigning = -1;
        for (var i = 0; i < keyButtons.Count; i++)
        {
            keyButtons[i].Content = KeyName(preferences.Keys[i]);
            keyButtons[i].Foreground = Brushes.White;
        }
        KeyLabel.Text = KeyName(preferences.Keys[0]);
    }

    private static string KeyName(Key key) => key switch
    {
        Key.Space => "Пробел", Key.Return => "Ввод", Key.Back => "Назад",
        Key.Left => "Влево", Key.Right => "Вправо", Key.Up => "Вверх", Key.Down => "Вниз",
        >= Key.D0 and <= Key.D9 => ((int)key - (int)Key.D0).ToString(),
        _ => key.ToString()
    };

    private void HotKey(object sender, KeyEventArgs e)
    {
        if (e.Handled || Keyboard.Modifiers != ModifierKeys.None || closing) return;
        if (assigning >= 0)
        {
            e.Handled = true;
            if (e.IsRepeat) return;
            if (e.Key == Key.Escape) { CancelAssignment(); return; }
            if (e.Key is Key.None or Key.Tab or Key.System or Key.ImeProcessed or Key.DeadCharProcessed ||
                preferences.Keys.Where((_, i) => i != assigning).Contains(e.Key))
            {
                Report("Эта клавиша занята. Выберите другую.");
                return;
            }
            preferences.Keys[assigning] = e.Key;
            CancelAssignment();
            ScheduleSave();
            return;
        }
        if (e.Key == Key.Escape)
        {
            if (Keyboard.FocusedElement is ComboBox { IsDropDownOpen: true }) return;
            if (stageWindow != null) CloseScreen();
            else if (!DrawPage.IsVisible) ShowPage(DrawTab);
            else Shell.Focus();
            e.Handled = true;
            return;
        }
        var target = e.OriginalSource ?? Keyboard.FocusedElement;
        if (target is TextBoxBase or PasswordBox or ComboBox or Slider or ListBoxItem) return;
        if (target is ButtonBase && e.Key is Key.Space or Key.Return) return;
        if (EditorPage.IsVisible || SettingsPage.IsVisible) return;
        var action = Array.IndexOf(preferences.Keys, e.Key);
        if (action < 0 || !DrawPage.IsVisible && action is 0 or 4) return;
        e.Handled = true;
        if (e.IsRepeat) return;
        switch (action)
        {
            case 0: RunCommand(sender, e); break;
            case 1: Intro(sender, e); break;
            case 2: Blackout(sender, e); break;
            case 3: ToggleScreen(sender, e); break;
            case 4: RepeatLast(sender, e); break;
        }
    }
}
