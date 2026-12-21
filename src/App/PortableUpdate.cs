using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using Randomizer.Core.Updates;

namespace Randomizer;

// The installer is a second copy of this exact portable executable. No paths or
// shell commands are accepted on its command line.
internal static class PortableUpdate
{
    internal const string Switch = "--apply-update";
    internal const string Executable = "Randomizer.exe";
    private const string Instructions = "Инструкция.txt";
    private const string StagePrefix = ".randomizer-update-";
    private const string ReadyVariable = "RANDOMIZER_STARTUP_EVENT";
    private static readonly string[] Files = [Instructions, "Лицензии.txt", Executable];
    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(45);

    internal static Version Current { get; } = Version.Parse(typeof(PortableUpdate).Assembly.GetName().Version!.ToString(3));
    private static string BackupPrefix => $"Резервная копия {Current} ";
    private static string Root => Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory));
    private static string PipeName(Guid id) => $"Randomizer-Install-{id:N}";
    private static string StartupEvent(Guid id) => $"Local\\Randomizer-Ready-{id:N}";

    // A framework-dependent host cannot be copied or upgraded as one file.
#pragma warning disable IL3000
    internal static bool IsPortable => typeof(PortableUpdate).Assembly.Location.Length == 0 &&
        SamePath(Environment.ProcessPath, Path.Combine(Root, Executable));
#pragma warning restore IL3000

    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out int id);
    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out int id);

    private sealed record Plan(Version Version, Dictionary<string, string> Hashes);

    private static bool SamePath(string? a, string b) => a != null &&
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    private static void Require(bool condition, string message = "Не удалось подтвердить источник обновления.")
    {
        if (!condition) throw new InvalidDataException(message);
    }

    private static void CheckPath(string path)
    {
        Require((File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0, "Ссылки в файлах обновления запрещены.");
    }

    private static string Digest(string path)
    {
        CheckPath(path);
        using var file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file));
    }

    private static Guid GetId(string name, string prefix)
    {
        if (name.StartsWith(prefix, StringComparison.Ordinal) &&
            Guid.TryParseExact(name[prefix.Length..], "N", out var id) && id != Guid.Empty) return id;
        throw new InvalidDataException("Папка обновления не соответствует формату программы.");
    }

    internal static void Verify(string root, StagedUpdate staged, Version version)
    {
        CheckPath(root);
        var id = GetId(Path.GetFileName(staged.DirectoryPath), StagePrefix);
        Require(SamePath(staged.DirectoryPath, Path.Combine(root, $"{StagePrefix}{id:N}")));
        CheckPath(staged.DirectoryPath);
        Require(version > Current && version.Revision == -1, "Установка более ранней или той же версии запрещена.");
        Require(staged.Hashes.Count == Files.Length &&
            Directory.GetFileSystemEntries(staged.DirectoryPath).Length == Files.Length, "Состав обновления изменился.");
        foreach (var name in Files)
        {
            var path = Path.Combine(staged.DirectoryPath, name);
            Require(staged.Hashes.TryGetValue(name, out var hash) && Digest(path) == hash,
                $"Файл «{name}» изменился после проверки архива.");
        }
        var exe = Path.Combine(staged.DirectoryPath, Executable);
        using var input = File.OpenRead(exe);
        using var pe = new PEReader(input);
        Require(pe.PEHeaders.CoffHeader.Machine == Machine.Amd64 &&
            pe.PEHeaders.PEHeader?.Subsystem == Subsystem.WindowsGui &&
            (pe.PEHeaders.CoffHeader.Characteristics & Characteristics.Dll) == 0,
            "В архиве отсутствует программа Windows x64.");
        var metadata = FileVersionInfo.GetVersionInfo(exe);
        Require(new Version(metadata.FileMajorPart, metadata.FileMinorPart, metadata.FileBuildPart) == version &&
            metadata.FilePrivatePart == 0 && metadata.OriginalFilename?.Equals("Randomizer.dll", StringComparison.OrdinalIgnoreCase) == true,
            "Версия или имя программы в архиве не соответствует выпуску.");
    }

    internal static void Discard(StagedUpdate staged) => Discard(Root, staged);

    private static void Discard(string root, StagedUpdate staged)
    {
        try
        {
            var id = GetId(Path.GetFileName(staged.DirectoryPath), StagePrefix);
            Require(SamePath(staged.DirectoryPath, Path.Combine(root, $"{StagePrefix}{id:N}")));
            CheckPath(staged.DirectoryPath);
            foreach (var name in Files)
            {
                string path = Path.Combine(staged.DirectoryPath, name);
                if (File.Exists(path) && staged.Hashes.TryGetValue(name, out var hash) && Digest(path) == hash)
                    File.Delete(path);
            }
            Directory.Delete(staged.DirectoryPath, recursive: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // A changed file or a directory in use must be left intact.
        }
    }

    internal static async Task StartAsync(StagedUpdate staged, Version version)
    {
        Require(IsPortable, "Установка доступна в однофайловой версии программы.");
        var root = Root;
        var id = GetId(Path.GetFileName(staged.DirectoryPath), StagePrefix);
        var backup = Path.Combine(root, $"{BackupPrefix}{id:N}");
        var plan = new Plan(version, new(staged.Hashes, StringComparer.Ordinal));
        var oldHash = await Task.Run(() =>
        {
            Verify(root, staged, version);
            Require(!Directory.Exists(backup), "Резервная папка уже существует.");
            Directory.CreateDirectory(backup);
            CheckPath(backup);
            foreach (var name in Files)
            {
                var old = Path.Combine(root, name);
                if (!File.Exists(old) && name != Executable) continue;
                CheckPath(old);
                File.Copy(old, Path.Combine(backup, name));
            }
            return Digest(Path.Combine(root, Executable));
        });

        using var timeout = new CancellationTokenSource(HandshakeTimeout);
        await using var pipe = new NamedPipeServerStream(PipeName(id), PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var helper = StartChecked(backup, oldHash, helper: true);
        await pipe.WaitForConnectionAsync(timeout.Token);
        Require(GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var peer) && peer == helper.Id);
        await WriteMessage(pipe, JsonSerializer.Serialize(plan), timeout.Token);
        var status = await ReadMessage(pipe, timeout.Token);
        Require(status == "READY", status);
    }

    private static async Task WriteMessage(PipeStream pipe, string message, CancellationToken token)
    {
        var bytes = Encoding.UTF8.GetBytes(message);
        Require(bytes.Length is > 0 and <= 4096);
        await pipe.WriteAsync(BitConverter.GetBytes(bytes.Length), token);
        await pipe.WriteAsync(bytes, token);
    }

    private static async Task<string> ReadMessage(PipeStream pipe, CancellationToken token)
    {
        var size = new byte[4];
        await pipe.ReadExactlyAsync(size, token);
        int length = BitConverter.ToInt32(size);
        Require(length is > 0 and <= 4096);
        var bytes = new byte[length];
        await pipe.ReadExactlyAsync(bytes, token);
        return Encoding.UTF8.GetString(bytes);
    }

    private static Process StartChecked(string folder, string expectedHash, bool helper = false, Guid? ready = null)
    {
        var path = Path.Combine(folder, Executable);
        CheckPath(folder);
        CheckPath(path);
        // Keep writes and renames blocked between the final hash and CreateProcess.
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        Require(Convert.ToHexString(SHA256.HashData(file)) == expectedHash, "Контрольная сумма программы изменилась.");
        var start = new ProcessStartInfo(path) { UseShellExecute = false, WorkingDirectory = folder };
        if (helper) start.ArgumentList.Add(Switch);
        if (ready != null) start.Environment[ReadyVariable] = ready.Value.ToString("N");
        return Process.Start(start) ?? throw new IOException("Windows не удалось запустить программу.");
    }

    internal static async Task ApplyAsync()
    {
        Require(IsPortable);
        var backup = Root;
        var id = GetId(Path.GetFileName(backup), BackupPrefix);
        var root = Directory.GetParent(backup)!.FullName;
        CheckPath(backup);
        var stage = Path.Combine(root, $"{StagePrefix}{id:N}");
        using var timeout = new CancellationTokenSource(HandshakeTimeout);
        await using var pipe = new NamedPipeClientStream(".", PipeName(id), PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(5000, timeout.Token);
        Require(GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var pid));
        using var parent = Process.GetProcessById(pid);
        Require(SamePath(parent.MainModule?.FileName, Path.Combine(root, Executable)));
        var plan = JsonSerializer.Deserialize<Plan>(await ReadMessage(pipe, timeout.Token))
            ?? throw new InvalidDataException("Не получены параметры обновления.");
        var staged = new StagedUpdate(stage, plan.Hashes);
        Dictionary<string, string> previous = [];
        try
        {
            Verify(root, staged, plan.Version);
            foreach (var name in Files)
            {
                var original = Path.Combine(root, name);
                var copy = Path.Combine(backup, name);
                if (name != Executable && !File.Exists(original) && !File.Exists(copy)) continue;
                previous[name] = Digest(original);
                Require(previous[name] == Digest(copy), $"Не удалось проверить резервную копию «{name}».");
            }
        }
        catch (Exception ex)
        {
            await WriteMessage(pipe, ex.Message, timeout.Token);
            return;
        }
        await WriteMessage(pipe, "READY", timeout.Token);
        await parent.WaitForExitAsync(timeout.Token);

        var replaced = new List<string>();
        try
        {
            Verify(root, staged, plan.Version);
            foreach (var name in Files)
            {
                var target = Path.Combine(root, name);
                // Operators may have customized their local operating instructions.
                if (name == Instructions && File.Exists(target)) continue;
                if (previous.TryGetValue(name, out var old)) Require(Digest(target) == old, "Файл программы изменён извне.");
                await MoveIntoPlace(Path.Combine(stage, name), target, overwrite: old != null);
                replaced.Add(name);
                Require(Digest(target) == plan.Hashes[name]);
            }
            await ConfirmStartup(root, plan.Hashes[Executable]);
        }
        catch (StartupPendingException ex)
        {
            throw new IOException($"{ex.Message}\n{backup}", ex);
        }
        catch (Exception failure)
        {
            try
            {
                await Restore(root, backup, stage, previous, replaced);
                using var restarted = StartChecked(root, previous[Executable]);
            }
            catch (Exception rollback)
            {
                throw new IOException($"Не удалось восстановить программу автоматически. Резервная копия находится в папке {backup}. " +
                    $"Папка Data не заменялась. {rollback.Message}", rollback);
            }
            throw new IOException($"Установка отменена. Восстановлена версия {Current}. {failure.Message}", failure);
        }
        Discard(root, staged);
    }

    private static async Task MoveIntoPlace(string source, string destination, bool overwrite)
    {
        // Windows may keep an executable mapped briefly after the process has signaled exit.
        // Retry only access and sharing failures, never the download, launch or selection.
        var elapsed = Stopwatch.StartNew();
        int delay = 100;
        while (true)
        {
            try
            {
                File.Move(source, destination, overwrite);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException &&
                (ex.HResult & 0xFFFF) is 5 or 32 or 33 && elapsed.Elapsed < TimeSpan.FromSeconds(15))
            {
                await Task.Delay(delay);
                delay = Math.Min(750, delay * 2);
            }
        }
    }

    private static async Task Restore(string root, string backup, string stage, Dictionary<string, string> previous, List<string> replaced)
    {
        CheckPath(root);
        CheckPath(backup);
        CheckPath(stage);
        foreach (var name in replaced.AsEnumerable().Reverse())
        {
            string target = Path.Combine(root, name);
            if (!previous.TryGetValue(name, out var old))
            {
                File.Delete(target);
                continue;
            }
            string temp = Path.Combine(stage, $"restore-{Guid.NewGuid():N}.tmp");
            File.Copy(Path.Combine(backup, name), temp);
            Require(Digest(temp) == old, "Резервная копия изменилась.");
            await MoveIntoPlace(temp, target, true);
        }
    }

    private sealed class StartupPendingException(string message) : IOException(message);

    private static async Task ConfirmStartup(string root, string hash)
    {
        var id = Guid.NewGuid();
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, StartupEvent(id), out var created);
        Require(created);
        using var updated = StartChecked(root, hash, ready: id);
        var elapsed = Stopwatch.StartNew();
        while (!updated.HasExited)
        {
            if (ready.WaitOne(0)) return;
            if (elapsed.Elapsed > TimeSpan.FromSeconds(60))
                throw new StartupPendingException("Новая версия ещё работает, но не подтвердила запуск за минуту. " +
                    "Файлы работающей программы не заменены повторно. Проверьте пульт. При необходимости закройте его и верните прежние файлы из резервной копии.");
            await Task.Delay(150);
        }
        if (!ready.WaitOne(0)) throw new IOException("Новая версия завершилась до открытия пульта.");
    }

    internal static void NotifyReady()
    {
        var token = Environment.GetEnvironmentVariable(ReadyVariable);
        Environment.SetEnvironmentVariable(ReadyVariable, null);
        if (!Guid.TryParseExact(token, "N", out var id)) return;
        if (EventWaitHandle.TryOpenExisting(StartupEvent(id), out var ready))
        {
            using (ready) ready.Set();
        }
    }
}
