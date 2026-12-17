using System.Text.RegularExpressions;
using FlowForge.Blocks;

namespace FlowForge.Storage;

/// <summary>Файловое хранилище поверх локальной ФС (§4.1). Все пути резолвятся от Root и
/// не могут его покинуть (root-jail — защита от ../../-побегов).</summary>
public sealed partial class LocalFileStorage(StorageOptions options) : IFileStorage
{
    private readonly string _root = Path.GetFullPath(options.FilesRoot);

    public string Root => _root;

    public Task<Stream> ReadAsync(string path, CancellationToken ct)
    {
        var full = Resolve(path);
        ct.ThrowIfCancellationRequested();
        if (!File.Exists(full))
            throw new FileNotFoundException($"Файл не найден: {path}", path);
        return Task.FromResult<Stream>(File.OpenRead(full));
    }

    public async Task WriteAsync(string path, Stream content, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(content);
        var full = Resolve(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        await using var target = File.Create(full);
        await content.CopyToAsync(target, ct);
    }

    public Task CopyAsync(string fromPath, string toPath, CancellationToken ct)
    {
        var from = Resolve(fromPath);
        var to = Resolve(toPath);
        ct.ThrowIfCancellationRequested();
        if (!File.Exists(from))
            throw new FileNotFoundException($"Файл не найден: {fromPath}", fromPath);
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        File.Copy(from, to, overwrite: true);
        return Task.CompletedTask;
    }

    public Task DeleteAsync(string path, CancellationToken ct)
    {
        var full = Resolve(path);
        ct.ThrowIfCancellationRequested();
        if (File.Exists(full))
            File.Delete(full);
        return Task.CompletedTask;
    }

    public Task<bool> ExistsAsync(string path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(File.Exists(Resolve(path)));
    }

    public async Task AppendAsync(string path, Stream content, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(content);
        var full = Resolve(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        await using var target = new FileStream(full, FileMode.Append, FileAccess.Write);
        await content.CopyToAsync(target, ct);
    }

    public Task MoveAsync(string fromPath, string toPath, CancellationToken ct)
    {
        var from = Resolve(fromPath);
        var to = Resolve(toPath);
        ct.ThrowIfCancellationRequested();
        if (!File.Exists(from))
            throw new FileNotFoundException($"Файл не найден: {fromPath}", fromPath);
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        File.Move(from, to, overwrite: true);
        return Task.CompletedTask;
    }

    public Task<FileEntry?> InfoAsync(string path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var full = Resolve(path);
        if (!File.Exists(full))
            return Task.FromResult<FileEntry?>(null);
        var info = new FileInfo(full);
        return Task.FromResult<FileEntry?>(new FileEntry(
            Path.GetRelativePath(_root, full).Replace(Path.DirectorySeparatorChar, '/'),
            info.Name, info.Length, info.LastWriteTimeUtc));
    }

    public Task CreateFolderAsync(string path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Resolve(path));
        return Task.CompletedTask;
    }

    public Task DeleteFolderAsync(string path, bool recursive, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var full = Resolve(path);
        if (Directory.Exists(full))
            Directory.Delete(full, recursive);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<FileEntry>> ListAsync(string folder, string? mask, bool recursive, CancellationToken ct)
    {
        var dir = Resolve(string.IsNullOrEmpty(folder) ? "." : folder);
        if (!Directory.Exists(dir))
            return Task.FromResult<IReadOnlyList<FileEntry>>([]);

        var regex = mask is null ? null : new Regex(
            "^" + Regex.Escape(mask).Replace(@"\*", ".*").Replace(@"\?", ".") + "$",
            RegexOptions.Compiled);
        var option = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
        var entries = new List<FileEntry>();

        foreach (var file in Directory.EnumerateFiles(dir, "*", option))
        {
            ct.ThrowIfCancellationRequested();
            var name = Path.GetFileName(file);
            if (regex is not null && !regex.IsMatch(name)) continue;
            var info = new FileInfo(file);
            entries.Add(new FileEntry(
                Path.GetRelativePath(_root, file).Replace(Path.DirectorySeparatorChar, '/'),
                name,
                info.Length,
                info.LastWriteTimeUtc));
        }

        IReadOnlyList<FileEntry> result = [.. entries.OrderBy(e => e.Path, StringComparer.Ordinal)];
        return Task.FromResult(result);
    }

    private string Resolve(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new InvalidOperationException("IFileStorage: путь пуст");
        var full = Path.GetFullPath(Path.Combine(_root, path.TrimStart('/')));
        var prefix = _root.EndsWith(Path.DirectorySeparatorChar) ? _root : _root + Path.DirectorySeparatorChar;
        // сам корень допустим (листинг "."), побег за корень — нет (root-jail §4.1)
        if (full != _root && !full.StartsWith(prefix, StringComparison.Ordinal))
            throw new InvalidOperationException(
                $"IFileStorage: путь '{path}' выходит за корень {Root} (root-jail, §4.1)");
        return full;
    }
}
