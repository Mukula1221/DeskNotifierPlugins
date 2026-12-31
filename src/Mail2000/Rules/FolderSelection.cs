using DeskKit.Forms;
using DeskNotifier.Plugins.Mail2000.Imap;

namespace DeskNotifier.Plugins.Mail2000.Rules;

internal static class FolderSelection
{
    private static readonly HashSet<string> SystemNames = new(StringComparer.OrdinalIgnoreCase)
    {
        // 網頁上的名稱，和 IMAP 裡的名稱（真的主機上看到的）
        "資源回收筒", "垃圾郵件", "寄件備份", "草稿夾",
        "回收筒", "廣告信匣", "寄件備份匣", "草稿匣",
        "Trash", "Deleted Items", "Junk", "Spam", "Sent", "Sent Items", "Drafts",
    };

    private static readonly string[] TrashNames = ["資源回收筒", "回收筒", "Trash", "Deleted Items"];

    public static IReadOnlyList<MailFolder> Watched(IReadOnlyList<MailFolder> all, IReadOnlyCollection<string> skipped)
    {
        var tree = new Tree(all);
        var result = new List<MailFolder>();
        foreach (var folder in all)
        {
            if (folder.Role == FolderRole.Inbox)
            {
                result.Add(folder);
                continue;
            }
            if (!folder.CanOpen || tree.IsSystem(folder)) continue;
            // 收件夾本身在 skipped 裡不影響它底下的資料夾
            if (tree.SelfAndAncestors(folder).Any(f => f.Role != FolderRole.Inbox && skipped.Contains(f.FullName))) continue;
            result.Add(folder);
        }
        return result;
    }

    /// <summary>信要移過去的資源回收筒：先看主機標出來的，沒有的話找最上層叫這幾個名稱的。都沒有是 null。</summary>
    public static MailFolder? Trash(IReadOnlyList<MailFolder> all)
    {
        var tree = new Tree(all);
        return all.FirstOrDefault(f => f.Role == FolderRole.Trash && f.CanOpen)
            ?? TrashNames.Select(name => all.FirstOrDefault(f => f.CanOpen && f.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && tree.IsTop(f)))
                .FirstOrDefault(f => f is not null);
    }

    public static IReadOnlyList<FieldChoice> Choices(IReadOnlyList<MailFolder> all)
    {
        var tree = new Tree(all);
        var offered = all.Where(f => f.Role != FolderRole.Inbox && !tree.IsSystem(f)).ToList();
        var offeredNames = offered.Select(f => f.FullName).ToHashSet();

        string? ParentOf(MailFolder f)
        {
            var parent = tree.ParentOf(f);
            return parent is not null && offeredNames.Contains(parent.FullName) ? parent.FullName : null;
        }

        var children = offered.ToLookup(ParentOf);
        var result = new List<FieldChoice>();
        void Walk(string? parent)
        {
            foreach (var folder in children[parent])
            {
                result.Add(new FieldChoice(folder.FullName, folder.Name) { Parent = parent });
                Walk(folder.FullName);
            }
        }
        Walk(null);
        return result;
    }

    public static string DisplayPath(MailFolder folder, IReadOnlyList<MailFolder> all)
    {
        if (folder.Role == FolderRole.Inbox) return "收件夾";
        var names = new Tree(all).SelfAndAncestors(folder)
            .Where(f => f.Role != FolderRole.Inbox)
            .Select(f => f.Name)
            .Reverse();
        return string.Join("/", names);
    }

    private sealed class Tree
    {
        private readonly Dictionary<string, MailFolder> _byName = new();

        public Tree(IReadOnlyList<MailFolder> all)
        {
            foreach (var f in all) _byName.TryAdd(f.FullName, f);
        }

        // 上層找不到（ParentFullName 對不到任何資料夾）時當成最上層；上層鏈繞回自己（循環）也當成最上層
        public MailFolder? ParentOf(MailFolder folder)
        {
            if (folder.ParentFullName is null || !_byName.TryGetValue(folder.ParentFullName, out var parent)) return null;
            var seen = new HashSet<string> { folder.FullName };
            for (MailFolder? p = parent; p is not null;)
            {
                if (!seen.Add(p.FullName)) return null;
                p = p.ParentFullName is not null && _byName.TryGetValue(p.ParentFullName, out var next) ? next : null;
            }
            return parent;
        }

        public IEnumerable<MailFolder> SelfAndAncestors(MailFolder folder)
        {
            var seen = new HashSet<string>();
            for (MailFolder? f = folder; f is not null && seen.Add(f.FullName); f = ParentOf(f))
                yield return f;
        }

        public bool IsSystem(MailFolder folder) => SelfAndAncestors(folder).Any(IsSystemSelf);

        private bool IsSystemSelf(MailFolder f)
        {
            if (f.Role is FolderRole.Trash or FolderRole.Junk or FolderRole.Sent or FolderRole.Drafts) return true;
            return f.Role != FolderRole.Inbox && SystemNames.Contains(f.Name) && IsTop(f);
        }

        // 主機有 INBOX. 前綴時，INBOX.Trash 的上層是收件夾，也算最上層
        public bool IsTop(MailFolder f) => ParentOf(f) is null or { Role: FolderRole.Inbox };
    }
}
