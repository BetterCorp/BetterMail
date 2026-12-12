namespace BetterMail.App;

public sealed partial class MainWindowViewModel
{
    // Folder IDs are scoped to a mailbox. Keep the live items so count and name
    // refreshes do not require rebuilding the index or invalidate parent lookups.
    private Dictionary<(string Mailbox, string Id), MailFolderItem>? _folderIndex;

    internal MailFolderItem? FindFolder(string mailboxId, string providerId)
    {
        _folderIndex ??= Folders.ToDictionary(folder => (folder.MailboxId, folder.ProviderId));
        return _folderIndex.GetValueOrDefault((mailboxId, providerId));
    }

    private IEnumerable<MailFolderItem> FolderAncestry(MailFolderItem? folder)
    {
        if (folder is null) yield break;
        yield return folder;
        if (folder.ParentProviderId is null) yield break;

        var seen = new HashSet<string>(StringComparer.Ordinal) { folder.ProviderId };
        while (folder.ParentProviderId is { } parent && seen.Add(parent) &&
               FindFolder(folder.MailboxId, parent) is { } next)
        {
            yield return next;
            folder = next;
        }
    }

    private string MailFolderPath(string mailboxId, string folderProviderId)
    {
        var folder = FindFolder(mailboxId, folderProviderId);
        if (folder is null) return "Unknown folder";
        if (folder.ParentProviderId is null) return folder.DisplayName;
        return string.Join(" / ", FolderAncestry(folder).Reverse().Select(item => item.DisplayName));
    }

    private bool IsArchiveFolder(MailFolderItem? folder) =>
        FolderAncestry(folder).Any(item =>
            string.Equals(item.WellKnownName, "archive", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(item.DisplayName, "Archive", StringComparison.OrdinalIgnoreCase) ||
            item.DisplayName.StartsWith("Online Archive", StringComparison.OrdinalIgnoreCase) ||
            item.DisplayName.StartsWith("In-Place Archive", StringComparison.OrdinalIgnoreCase));

    internal IReadOnlyList<FolderMatch> FindFolders(string text)
    {
        var terms = text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (terms.Length == 0) return [];
        var addresses = Mailboxes.ToDictionary(mailbox => mailbox.Id, mailbox => mailbox.Address);
        var matches = new List<FolderMatch>();
        foreach (var folder in Folders)
        {
            var path = MailFolderPath(folder.MailboxId, folder.ProviderId);
            var address = addresses.GetValueOrDefault(folder.MailboxId, folder.MailboxId);
            if (terms.All(term => path.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                                  address.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                                  folder.MailboxDisplayName.Contains(term, StringComparison.OrdinalIgnoreCase)))
                matches.Add(new(folder, path, address));
        }
        return matches.OrderByDescending(match => match.Item.DisplayName.StartsWith(terms[^1], StringComparison.OrdinalIgnoreCase))
            .ThenBy(match => match.Path, StringComparer.OrdinalIgnoreCase)
            .ThenBy(match => match.Address, StringComparer.OrdinalIgnoreCase).ToArray();
    }
}

public sealed record FolderMatch(MailFolderItem Item, string Path, string Address)
{
    public string Location => $"{Address} · {Path}";
}
