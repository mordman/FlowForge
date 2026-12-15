namespace FlowForge.Storage;

/// <summary>Настройки хранилищ M1.2 (§1.3, §4.1).</summary>
public sealed class StorageOptions
{
    /// <summary>Корень файлового дерева сценариев (root-jail FS/ZIP-блоков).</summary>
    public string FilesRoot { get; set; } = Path.Combine(Path.GetTempPath(), "flowforge-files");

    /// <summary>Корень BinaryStore (блоб-хранилище, недоступно блокам напрямую).</summary>
    public string BinaryRoot { get; set; } = Path.Combine(Path.GetTempPath(), "flowforge-binary");

    /// <summary>TTL бинарных ссылок; GC собирает блобы с refCount=0 после истечения (§1.3).</summary>
    public TimeSpan BinaryTtl { get; set; } = TimeSpan.FromDays(7);
}
