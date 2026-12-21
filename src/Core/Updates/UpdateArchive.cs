using System.Buffers.Binary;
using System.Collections.ObjectModel;
using System.IO.Compression;
using System.Security.Cryptography;

namespace Randomizer.Core.Updates;

internal static class UpdateArchive
{
    private static readonly string[] Names = ["Randomizer.exe", "Инструкция.txt", "Лицензии.txt"];

    public static async Task<IReadOnlyDictionary<string, string>> ExtractAsync(Stream zip,
        string folder, string archiveName, CancellationToken token)
    {
        // Portable.ps1 создаёт обычный однотомный ZIP с тремя записями без комментария.
        // Ограничиваем каталог до создания объектов ZipArchiveEntry по недоверенным полям ZIP.
        if (zip.Length < 22) throw InvalidPackage();
        zip.Position = zip.Length - 22;
        byte[] end = new byte[22];
        await zip.ReadExactlyAsync(end, token).ConfigureAwait(false);
        if (BinaryPrimitives.ReadUInt32LittleEndian(end) != 0x06054B50 ||
            BinaryPrimitives.ReadUInt32LittleEndian(end.AsSpan(4)) != 0 ||
            BinaryPrimitives.ReadUInt16LittleEndian(end.AsSpan(8)) != Names.Length ||
            BinaryPrimitives.ReadUInt16LittleEndian(end.AsSpan(10)) != Names.Length ||
            BinaryPrimitives.ReadUInt16LittleEndian(end.AsSpan(20)) != 0)
            throw InvalidPackage();
        long size = BinaryPrimitives.ReadUInt32LittleEndian(end.AsSpan(12));
        long offset = BinaryPrimitives.ReadUInt32LittleEndian(end.AsSpan(16));
        if (size > 4096 || size + offset != zip.Length - end.Length) throw InvalidPackage();

        zip.Position = 0;
        using var archive = new ZipArchive(zip, ZipArchiveMode.Read, leaveOpen: true);
        if (archive.Entries.Count != Names.Length) throw InvalidPackage();
        string prefix = Path.GetFileNameWithoutExtension(archiveName) + "/";
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string name in Names)
        {
            token.ThrowIfCancellationRequested();
            var entry = archive.GetEntry(prefix + name);
            long limit = (name == Names[0] ? 256L : 8L) * 1024 * 1024;
            if (entry == null || entry.Length <= 0 || entry.Length > limit ||
                (entry.ExternalAttributes & (int)(FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 ||
                ((entry.ExternalAttributes >> 16) & 0xF000) is not (0 or 0x8000))
                throw InvalidPackage();

            // Путь назначения всегда взят из локального списка, а не из имени записи ZIP.
            await using var input = await entry.OpenAsync(token).ConfigureAwait(false);
            await using var output = new FileStream(Path.Combine(folder, name), FileMode.CreateNew,
                FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = new byte[65536];
            int count;
            while ((count = await input.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
            {
                if (output.Position + count > entry.Length) throw InvalidPackage();
                hash.AppendData(buffer, 0, count);
                await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
            }
            if (output.Position != entry.Length) throw InvalidPackage();
            await output.FlushAsync(token).ConfigureAwait(false);
            hashes.Add(name, Convert.ToHexString(hash.GetHashAndReset()));
        }
        return new ReadOnlyDictionary<string, string>(hashes);
    }

    private static InvalidDataException InvalidPackage() =>
        new("Неверный состав или формат архива обновления. Установка отменена.");

    internal static void Discard(string folder)
    {
        try
        {
            if (File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint)) return;
            foreach (string name in Names) File.Delete(Path.Combine(folder, name));
            Directory.Delete(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // При занятом файле не трогаем чужие файлы и сохраняем исходную ошибку.
        }
    }
}
