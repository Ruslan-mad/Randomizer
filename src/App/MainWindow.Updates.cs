using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using Randomizer.Core.Updates;

namespace Randomizer;

public partial class MainWindow
{
    private sealed record UpdateOptions(string Repository, bool CheckAtStartup);
    private UpdateOptions updateOptions = new("", true);
    private readonly GitHubUpdateClient updateClient = new();
    private CancellationTokenSource? updateRequest;
    private UpdateRelease? updateRelease;
    private StagedUpdate? stagedUpdate;
    private bool downloading;
    private bool installing;
    private bool restartApproved;
    private bool repositoryChanged;
    private string UpdateSettingsPath => Path.Combine(machinePath ?? dataPath, "updates.json");
    private static string ProgramFolder => Path.GetFullPath(AppContext.BaseDirectory);
    private static string DefaultRepository => typeof(MainWindow).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(a => a.Key == "GitHubRepository")?.Value ?? "";

    private void InitUpdates()
    {
        InstalledVersion.Text = $"Установлена версия {PortableUpdate.Current}";
        SetUpdateStatus("Проверка ещё не выполнялась", "Доступны стабильные выпуски для Windows x64.");
        try
        {
            var options = File.Exists(UpdateSettingsPath)
                ? JsonSerializer.Deserialize<UpdateOptions>(File.ReadAllText(UpdateSettingsPath))
                    ?? throw new InvalidDataException()
                : new UpdateOptions(DefaultRepository, true);
            updateOptions = options with { Repository = string.IsNullOrEmpty(options.Repository) ? "" :
                GitHubUpdateClient.NormalizeRepository(options.Repository) };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or ArgumentException)
        {
            updateOptions = new("", false);
            SetUpdateStatus("Настройки обновлений недоступны", "Укажите источник обновлений заново.", "AmberBrush");
        }
        AutoCheck.IsChecked = updateOptions.CheckAtStartup;
        RepositoryBox.Text = updateOptions.Repository;
        RepositoryBox.TextChanged += (_, _) => RefreshUpdateActions();
        RefreshUpdateActions();
    }

    private void CheckAtLaunch()
    {
        if (updateOptions.CheckAtStartup && updateOptions.Repository.Length > 0) _ = CheckUpdatesAsync();
    }

    private bool SaveUpdateOptions(UpdateOptions value)
    {
        try
        {
            var path = UpdateSettingsPath;
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));
            if (File.Exists(path)) File.Replace(path + ".tmp", path, path + ".bak");
            else File.Move(path + ".tmp", path);
            updateOptions = value;
            return true;
        }
        catch (Exception ex)
        {
            SetUpdateStatus("Настройки обновлений не сохранены", $"Проверьте доступ к папке настроек приложения. {ex.Message}", "AmberBrush");
            return false;
        }
    }

    private void ChangeAutoCheck(object sender, RoutedEventArgs e)
    {
        if (!SaveUpdateOptions(updateOptions with { CheckAtStartup = AutoCheck.IsChecked == true }))
            AutoCheck.IsChecked = updateOptions.CheckAtStartup;
    }

    private void ChangeRepository(object sender, RoutedEventArgs e)
    {
        if (updateRequest != null || installing) return;
        try
        {
            string repo = GitHubUpdateClient.NormalizeRepository(RepositoryBox.Text);
            if (!repo.Equals(updateOptions.Repository, StringComparison.OrdinalIgnoreCase) &&
                !Dialog.Show(this, "Сменить источник обновлений?",
                    $"Новый источник — github.com/{repo}.\n\nЕго владелец сможет поставлять исполняемые файлы. Подтвердите смену, только если доверяете владельцу.",
                    "Доверять и сохранить")) return;
            if (!SaveUpdateOptions(updateOptions with { Repository = repo })) return;
            RepositoryBox.Text = repo;
            ForgetRelease();
            SetUpdateStatus("Источник сохранён", "Проверьте наличие обновлений в выбранном репозитории.");
        }
        catch (ArgumentException ex) { SetUpdateStatus("Проверьте адрес", ex.Message, "AmberBrush"); }
        RefreshUpdateActions();
    }

    private void SetUpdateStatus(string title, string detail, string brush = "MutedBrush")
    {
        UpdateTitle.Text = title;
        UpdateDetail.Text = detail;
        UpdateStatusDot.Fill = ColorOf(brush);
    }

    private string? InstallBlocker()
    {
        if (!CanEdit) return "Завершите розыгрыш, раскрытие результата или повтор.";
        if (stageWindow != null) return "Закройте экран зрителей перед установкой.";
        if (practice) return "Выйдите из репетиции перед установкой.";
        if (!PortableUpdate.IsPortable) return "Для установки нужна однофайловая сборка Randomizer.exe.";
        return null;
    }

    private void RefreshUpdateActions()
    {
        repositoryChanged = RepositoryBox.Text.Trim() != updateOptions.Repository;
        bool busy = updateRequest != null;
        bool ready = stagedUpdate != null;
        string? blocked = InstallBlocker();
        RepositoryBox.IsEnabled = !busy && !installing;
        SaveRepository.IsEnabled = repositoryChanged && !busy && !installing;
        RepositoryHelp.Text = repositoryChanged ? "Сохраните изменения для проверки нового источника." :
            updateOptions.Repository.Length == 0 ? "Введите автора и название проекта через косую черту." :
            $"Источник выпусков · github.com/{updateOptions.Repository}";
        CheckUpdate.IsEnabled = !installing && (busy || !repositoryChanged && updateOptions.Repository.Length != 0);
        CheckLabel.Text = busy ? "Отменить" : "Проверить обновления";
        DownloadTrack.Visibility = VisibleIf(downloading);
        ReleasePanel.Visibility = VisibleIf(updateRelease != null && !repositoryChanged);
        UpdateAction.Content = installing ? "Подготовка…" : ready ? "Установить и перезапустить" :
            downloading ? "Скачивание…" : "Скачать и проверить";
        UpdateAction.IsEnabled = !busy && !installing && !repositoryChanged && (!ready || blocked == null);
        InstallHint.Text = ready ? blocked ?? "Проверка завершена. При установке пульт закроется." :
            "Перед установкой проверим архив и контрольную сумму SHA-256.";
        UpdateIndicator.Visibility = VisibleIf(updateRelease != null);
        UpdateTabDot.Visibility = VisibleIf(updateRelease != null && UpdatesSection.Visibility != Visibility.Visible);
        SettingsButton.ToolTip = updateRelease == null ? "Настройки" : $"Настройки · доступна версия {updateRelease.Version}";
    }

    private async void RequestCheck(object sender, RoutedEventArgs e)
    {
        if (updateRequest != null) { updateRequest.Cancel(); return; }
        if (!repositoryChanged && !installing) await CheckUpdatesAsync();
    }

    private void ForgetRelease()
    {
        updateRelease = null;
        if (stagedUpdate != null && !restartApproved) PortableUpdate.Discard(stagedUpdate);
        stagedUpdate = null;
    }

    private async Task CheckUpdatesAsync()
    {
        if (closing || updateRequest != null) return;
        using var request = new CancellationTokenSource();
        updateRequest = request;
        ForgetRelease();
        SetUpdateStatus("Проверяем GitHub…", "Работу на пульте можно продолжать.", "AccentBrush");
        RefreshUpdateActions();
        try
        {
            var release = await updateClient.CheckAsync(updateOptions.Repository, PortableUpdate.Current, request.Token);
            if (closing) return;
            request.Token.ThrowIfCancellationRequested();
            updateRelease = release;
            if (release == null)
                SetUpdateStatus("Установлена актуальная версия", $"Проверено {DateTime.Now:dd.MM.yyyy в HH:mm}.", "AccentBrush");
            else
            {
                SetUpdateStatus("Доступно обновление", $"Найден стабильный выпуск {release.Tag}.", "AccentBrush");
                ReleaseTitle.Text = $"Что нового в версии {release.Version}";
                ReleaseSize.Text = $"{release.ArchiveSize / 1048576d:N1} МБ  ·  Windows x64";
                ReleaseNotes.Text = string.IsNullOrWhiteSpace(release.Notes) ? "Описание выпуска отсутствует." : release.Notes;
            }
        }
        catch (OperationCanceledException) { SetUpdateStatus("Проверка отменена", "Файлы программы не изменились."); }
        catch (Exception ex) { SetUpdateStatus("Проверка не удалась", ex.Message, "AmberBrush"); }
        finally
        {
            updateRequest = null;
            if (!closing) RefreshUpdateActions();
        }
    }

    private async void DownloadOrInstall(object sender, RoutedEventArgs e)
    {
        if (closing || projectTransition || updateRequest != null || installing || repositoryChanged || updateRelease is not { } release ||
            release.Repository != updateOptions.Repository) return;
        if (stagedUpdate == null)
        {
            if (Dialog.Show(this, "Скачать обновление?",
                $"Версия {release.Version} из github.com/{release.Repository}\nРазмер архива — {release.ArchiveSize / 1048576d:N1} МБ.\n\nПосле проверки архива потребуется подтвердить установку.",
                "Скачать")) await DownloadAsync(release);
            return;
        }
        if (InstallBlocker() != null || !Dialog.Show(this, "Установить обновление?",
            $"Пульт закроется и запустится с версией {release.Version} из github.com/{release.Repository}.\n\nРядом с программой останется резервная копия предыдущей версии. Папка Data и существующая инструкция сохранятся.",
            "Установить")) return;
        if (InstallBlocker() != null || !SavePreferences() || !appearance.Flush())
        {
            SetUpdateStatus("Установка отложена", InstallBlocker() ?? "Не удалось сохранить настройки программы.", "AmberBrush");
            return;
        }
        if (projectSession != null)
        {
            if (!ProjectIdle) return;
            projectTransition = true;
            Shell.IsEnabled = false;
            try
            {
                if (!await FinishProjectAsync()) return;
            }
            finally
            {
                projectTransition = false;
                Shell.IsEnabled = true;
            }
        }
        installing = true;
        IsEnabled = false;
        RefreshUpdateActions();
        try
        {
            await PortableUpdate.StartAsync(stagedUpdate, release.Version);
            restartApproved = true;
            projectCloseApproved = projectSession != null;
            Close();
        }
        catch (Exception ex)
        {
            IsEnabled = true;
            installing = false;
            ForgetRelease();
            SetUpdateStatus("Не удалось начать установку", ex.Message, "AmberBrush");
            RefreshUpdateActions();
        }
    }

    private async Task DownloadAsync(UpdateRelease release)
    {
        using var request = new CancellationTokenSource();
        updateRequest = request;
        downloading = true;
        DownloadScale.ScaleX = 0;
        var progress = new Progress<long>(received =>
        {
            if (closing || updateRequest != request) return;
            DownloadScale.ScaleX = Math.Clamp((double)received / release.ArchiveSize, 0, 1);
            UpdateDetail.Text = $"Получено {received / 1048576d:N1} из {release.ArchiveSize / 1048576d:N1} МБ";
        });
        SetUpdateStatus("Получаем обновление…", "Проверяем сведения об архиве.", "AccentBrush");
        RefreshUpdateActions();
        StagedUpdate? result = null;
        try
        {
            result = await updateClient.StageAsync(release, ProgramFolder, request.Token, progress);
            await Task.Run(() => PortableUpdate.Verify(ProgramFolder, result, release.Version), request.Token);
            request.Token.ThrowIfCancellationRequested();
            stagedUpdate = result;
            SetUpdateStatus("Обновление готово", "Контрольные суммы файлов и версия программы проверены.", "AccentBrush");
        }
        catch (OperationCanceledException) { SetUpdateStatus("Скачивание отменено", "Файлы программы не изменились."); }
        catch (Exception ex) { SetUpdateStatus("Не удалось подготовить обновление", ex.Message, "AmberBrush"); }
        finally
        {
            if (result != null && stagedUpdate == null) PortableUpdate.Discard(result);
            downloading = false;
            updateRequest = null;
            if (!closing) RefreshUpdateActions();
        }
    }
}
