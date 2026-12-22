using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Microsoft.Win32;
using Randomizer.Core;

namespace Randomizer;

public partial class MainWindow
{
    private const string ProjectFilter = "Проект Рандомайзера (*.randomizer)|*.randomizer";
    private readonly EventPackageSession? projectSession;
    private readonly string? machinePath;
    private string? workingPath;
    private readonly DispatcherTimer projectDelay = new() { Interval = TimeSpan.FromMilliseconds(850) };
    private Task<bool>? projectWrite;
    private long projectRevision, savedProjectRevision;
    private bool projectStartup, projectTracking, projectTransition, projectCloseApproved, projectSaveFailed, projectOptionsPending;

    private bool ProjectDirty => projectOptionsPending || projectRevision != savedProjectRevision;
    private bool ProjectDataBusy => photoImporting || EditorPage.Content is Stage.AppearanceEditorControl { ImportingMedia: true };
    private bool ProjectIdle => !ProjectDataBusy && state is Live.Ready or Live.Winner or Live.Pending or Live.Replay;

    private void InitProject()
    {
        ProjectButton.Visibility = Visibility.Visible;
        RestoreLast.Visibility = Visibility.Collapsed;
        BrowseDataButton.Visibility = Visibility.Collapsed;
        DataHelp.Text = "История, настройки розыгрыша и медиа хранятся в файле проекта .randomizer. Для переноса достаточно этого файла.";
        DataRecoveryHelp.Text = "Приложение сохраняет изменения открытого проекта автоматически. Отдельную копию можно создать командой «Сохранить как».";
        store.Persisted += NoteProjectChanged;
        appearance.Persisted += NoteProjectChanged;
        sound.Persisted += NoteProjectChanged;
        projectDelay.Tick += async (_, _) =>
        {
            projectDelay.Stop();
            if (!closing && ProjectIdle && !projectTransition && ProjectDirty && projectSession!.PackagePath != null)
                await SaveProjectAsync();
        };
        Closed += async (_, _) =>
        {
            projectDelay.Stop();
            try { await projectSession!.DisposeAsync(); }
            finally
            {
                if (Application.Current is App app && ReferenceEquals(app.MainWindow, this)) app.Shutdown();
            }
        };
        RenderProjectStatus();
    }

    private void NoteProjectChanged()
    {
        if (!projectTracking || closing) return;
        ++projectRevision;
        QueueProjectSave(restart: true);
        RenderProjectStatus();
    }

    private void NoteProjectOptionsPending()
    {
        if (!projectTracking || closing) return;
        projectOptionsPending = true;
        RenderProjectStatus();
    }

    private void CompleteProjectOptions()
    {
        if (!projectOptionsPending) return;
        projectOptionsPending = false;
        RenderProjectStatus();
    }

    private void QueueProjectSave(bool restart = false)
    {
        if (closing || !ProjectDirty || projectSession?.PackagePath == null || projectTransition || !ProjectIdle ||
            projectWrite != null || projectSaveFailed && !restart) return;
        if (restart) projectDelay.Stop();
        projectDelay.Start();
    }

    private void RenderProjectStatus()
    {
        if (projectSession == null) return;
        string? path = projectSession.PackagePath;
        var name = path == null ? "Без имени" : Path.GetFileNameWithoutExtension(path);
        var status = projectWrite != null ? "Сохранение…" : projectSaveFailed ? "Ошибка сохранения" :
            ProjectDirty ? "Есть изменения" : path != null ? "Сохранён" : "";
        var caption = status.Length == 0 ? name : $"{name} · {status}";
        ProjectName.Text = name;
        ProjectStatus.Text = status;
        ProjectStatus.Foreground = ColorOf(projectSaveFailed ? "AmberBrush" :
            projectWrite != null || ProjectDirty ? "Ink" : path != null ? "AccentBrush" : "MutedBrush");
        ProjectButton.ToolTip = path == null ? caption : $"{caption}\n{path}";
        AutomationProperties.SetName(ProjectButton, $"Проект. {caption}");
        DataLocation.Text = path ?? "Проект ещё не сохранён.";
    }

    private void OpenProjectMenu(object sender, RoutedEventArgs e)
    {
        if (projectSession == null || projectTransition || installing) return;
        var menu = new ContextMenu { PlacementTarget = ProjectButton, Placement = PlacementMode.Bottom,
            Background = ColorOf("PanelBrush"), Foreground = ColorOf("Ink") };
        Add("Новый проект", () => ChangeProjectAsync(null), ProjectIdle);
        Add("Открыть…", OpenProjectAsync, ProjectIdle);
        menu.Items.Add(new Separator());
        Add("Сохранить", () => SaveProjectCommandAsync(false), ProjectIdle);
        Add("Сохранить как…", () => SaveProjectCommandAsync(true), ProjectIdle);
        ProjectButton.ContextMenu = menu;
        menu.IsOpen = true;

        void Add(string name, Func<Task> command, bool enabled)
        {
            var item = new MenuItem { Header = name, IsEnabled = enabled };
            item.Click += async (_, _) => await command();
            menu.Items.Add(item);
        }
    }

    private async Task OpenProjectAsync()
    {
        var dialog = new OpenFileDialog { Filter = ProjectFilter, CheckFileExists = true, Title = "Открыть проект" };
        if (dialog.ShowDialog(this) == true) await ChangeProjectAsync(dialog.FileName);
    }

    private string? ChooseProjectPath()
    {
        var dialog = new SaveFileDialog { Filter = ProjectFilter, DefaultExt = ".randomizer", AddExtension = true,
            OverwritePrompt = true, Title = "Сохранить проект",
            FileName = Path.GetFileName(projectSession!.PackagePath) ?? "Розыгрыш.randomizer" };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private async Task SaveProjectCommandAsync(bool copy)
    {
        if (!ProjectIdle || projectTransition || installing) return;
        var path = copy || projectSession!.PackagePath == null ? ChooseProjectPath() : projectSession.PackagePath;
        if (path == null) return;
        if (copy && IsCurrentProject(path))
        {
            Report("Для копии проекта выберите другой файл.");
            return;
        }
        await SaveProjectAsync(path);
    }

    private async Task<bool> SaveProjectAsync(string? path = null)
    {
        while (projectWrite is { } pending)
        {
            if (!await pending && path == null) return false;
        }
        projectDelay.Stop();
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        projectWrite = completion.Task;
        projectSaveFailed = false;
        RenderProjectStatus();
        long revision = projectRevision;
        bool success = false;
        try
        {
            if (path != null && Path.GetFullPath(path).StartsWith(
                Path.TrimEndingDirectorySeparator(dataPath) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Выберите папку вне временного каталога проекта.");
            if (!SavePreferences() || !appearance.Flush() || !sound.Flush())
                throw new IOException("Сначала устраните ошибку записи настроек в проекте.");
            revision = projectRevision;
            var metadata = new[] { "settings.json", "appearance.json", "sound.json" }.ToDictionary(
                name => name, name => File.ReadAllBytes(Path.Combine(dataPath, name)), StringComparer.OrdinalIgnoreCase);
            var referenced = ProjectMedia();
            if (path != null && !IsCurrentProject(path))
                await projectSession!.SaveAsAsync(path, referenced, metadata);
            else
                await projectSession!.CheckpointAsync(referenced, metadata);
            savedProjectRevision = revision;
            return success = true;
        }
        catch (Exception ex)
        {
            projectSaveFailed = true;
            Report($"Проект не сохранён. {ex.Message}");
            return false;
        }
        finally
        {
            projectWrite = null;
            completion.SetResult(success);
            RenderProjectStatus();
            if (success) QueueProjectSave();
        }
    }

    private IReadOnlyCollection<string> ProjectMedia()
    {
        var listedPhotos = preferences.EntriesByKind.GetValueOrDefault("3", "")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split('\t', 2))
            .Where(fields => fields.Length == 2).Select(fields => fields[1]);
        return appearance.ReferencedMedia().Concat(sound.ReferencedFiles()).Concat(listedPhotos)
            .Where(path => !string.IsNullOrWhiteSpace(path)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private bool IsCurrentProject(string path) => projectSession!.PackagePath is { } current &&
        string.Equals(Path.GetFullPath(path), Path.GetFullPath(current), StringComparison.OrdinalIgnoreCase);

    private async Task<bool> FinishProjectAsync(bool allowExitWithoutSaving = false)
    {
        if (projectWrite is { } pending) await pending;
        bool inputsSaved = (!saveDelay.IsEnabled && !projectOptionsPending || SavePreferences()) && appearance.Flush() && sound.Flush();
        if (inputsSaved && projectSession!.PackagePath != null && (!ProjectDirty || await SaveProjectAsync())) return true;
        if (!inputsSaved || projectSession!.PackagePath != null)
        {
            if (!allowExitWithoutSaving) return false;
            var failureDecision = Dialog.Choose(this, "Не удалось сохранить проект",
                "Попробуйте сохранить копию в другом месте. При выходе без сохранения последние изменения будут потеряны.",
                "Сохранить как", "Выйти без сохранения");
            if (failureDecision != 1) return failureDecision == 2;
            if (ChooseProjectPath() is not { } target) return false;
            if (!IsCurrentProject(target)) return await SaveProjectAsync(target);
            Report("Для копии проекта выберите другой файл.");
            return false;
        }
        if (!ProjectDirty) return true;
        var decision = Dialog.Choose(this, "Сохранить проект?", "В безымянном проекте есть изменения.",
            "Сохранить", "Не сохранять");
        if (decision == 2) return true;
        return decision == 1 && ChooseProjectPath() is { } path && await SaveProjectAsync(path);
    }

    private bool DeferProjectClose()
    {
        if (projectSession == null || projectCloseApproved) return false;
        if (projectTransition) return true;
        if (ProjectDataBusy || !ProjectIdle && state is not (Live.SaveFailed or Live.MarkFailed))
        {
            Report("Завершите или отмените текущее действие перед закрытием проекта.");
            return true;
        }
        projectTransition = true;
        Shell.IsEnabled = false;
        Dispatcher.BeginInvoke(async () =>
        {
            try
            {
                if (!await FinishProjectAsync(allowExitWithoutSaving: true)) return;
                projectCloseApproved = true;
                Close();
            }
            finally
            {
                projectTransition = projectCloseApproved = false;
                if (!closing) Shell.IsEnabled = true;
            }
        });
        return true;
    }

    private async Task ChangeProjectAsync(string? path)
    {
        if (projectTransition || !ProjectIdle || installing || path != null && IsCurrentProject(path)) return;
        projectTransition = true;
        Shell.IsEnabled = false;
        MainWindow? next = null;
        EventPackageSession? candidate = null;
        try
        {
            var sessionsRoot = workingPath!;
            candidate = path == null ? await EventPackageSession.CreateAsync(sessionsRoot) :
                await EventPackageSession.OpenAsync(path, sessionsRoot);
            if (!await FinishProjectAsync()) return;
            next = ForProject(candidate, machinePath!, sessionsRoot, startup: false);
            candidate = null;
            next.ShowActivated = ShowActivated;
            next.ShowInTaskbar = ShowInTaskbar;
            next.Left = Left;
            next.Top = Top;
            next.Width = Width;
            next.Height = Height;
            next.WindowState = WindowState == WindowState.Minimized ? WindowState.Normal : WindowState;
            next.Show();
            Application.Current.MainWindow = next;
            projectCloseApproved = true;
            Close();
        }
        catch (Exception ex)
        {
            if (next != null)
            {
                next.projectCloseApproved = true;
                next.Close();
            }
            Report($"Не удалось открыть проект. {ex.Message}");
        }
        finally
        {
            try
            {
                if (candidate != null) await candidate.DisposeAsync();
            }
            finally
            {
                projectTransition = projectCloseApproved = false;
                if (!closing)
                {
                    Shell.IsEnabled = true;
                    QueueProjectSave();
                }
            }
        }
    }
}
