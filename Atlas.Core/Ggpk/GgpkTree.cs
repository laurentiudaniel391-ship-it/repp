namespace Atlas.Core.Ggpk;

/// <summary>
/// Rebuilds a <see cref="GgpkNode"/> tree from a read archive, optionally
/// overriding file contents and/or restricting to a subset of paths.
/// Used by the M9 applier to write new archives without touching sources.
/// </summary>
public static class GgpkTreeBuilder
{
    public static GgpkNode Build(
        GgpkReader archive,
        IReadOnlyDictionary<string, byte[]>? overrides = null,
        IReadOnlySet<string>? onlyPaths = null)
    {
        ArgumentNullException.ThrowIfNull(archive);
        var root = GgpkNode.Dir("");

        foreach (GgpkFileEntry entry in archive.Files)
        {
            if (onlyPaths is not null && !onlyPaths.Contains(entry.Path))
                continue;

            byte[] data = overrides is not null && overrides.TryGetValue(entry.Path, out byte[]? replacement)
                ? replacement
                : archive.ReadFileBytes(entry);

            Insert(root, entry.Path.Split('/'), data);
        }
        return root;
    }

    private static void Insert(GgpkNode root, string[] segments, byte[] data)
    {
        GgpkNode current = root;
        for (int i = 0; i < segments.Length - 1; i++)
        {
            GgpkNode? child = current.Children.FirstOrDefault(
                c => c.IsDirectory && string.Equals(c.Name, segments[i], StringComparison.Ordinal));
            if (child is null)
            {
                child = GgpkNode.Dir(segments[i]);
                current.Children.Add(child);
            }
            current = child;
        }

        current.Children.Add(new GgpkNode
        {
            Name = segments[^1],
            IsDirectory = false,
            Data = data,
        });
    }
}
