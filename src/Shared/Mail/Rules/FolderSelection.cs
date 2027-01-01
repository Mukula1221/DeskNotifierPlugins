using DeskKit.Forms;
using DeskNotifier.Plugins.Mail.Imap;

namespace DeskNotifier.Plugins.Mail.Rules;

/// <summary>主機沒有標記號時，照名稱認系統資料夾。只看最上層的，使用者自己建的「專案/Trash」不算。</summary>
internal sealed record FolderRules
{
    /// <summary>網頁上的名稱，和 IMAP 裡的名稱（真的 Mail2000 主機上看到的）。</summary>
    public static FolderRules Default { get; } = new();

    public IReadOnlyList<string> TrashNames { get; init; } = ["資源回收筒", "回收筒", "Trash", "Deleted Items"];

    public IReadOnlyList<string> JunkNames { get; init; } = ["垃圾郵件", "廣告信匣", "Junk", "Spam"];

    /// <summary>寄件備份和草稿。</summary>
    public IReadOnlyList<string> OtherNames { get; init; } = ["寄件備份", "草稿夾", "寄件備份匣", "草稿匣", "Sent", "Sent Items", "Drafts"];

    /// <summary>這幾個資料夾底下都是主機自己的，不是使用者建的。</summary>
    public IReadOnlyList<string> HiddenRoots { get; init; } = [];

    public bool IsSystemName(string name) => TrashNames.Concat(JunkNames).Concat(OtherNames).Contains(name, StringComparer.OrdinalIgnoreCase);

    public bool IsHidden(MailFolder folder) => HiddenRoots.Any(root => folder.FullName.StartsWith(root, StringComparison.OrdinalIgnoreCase));
}

internal static class FolderSelection
{
    public static IReadOnlyList<MailFolder> Watched(IReadOnlyList<MailFolder> all, IReadOnlyCollection<string> skipped, FolderRules? rules = null)
    {
        var tree = new Tree(all, rules);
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
    public static MailFolder? Trash(IReadOnlyList<MailFolder> all, FolderRules? rules = null) => Find(all, FolderRole.Trash, (rules ?? FolderRules.Default).TrashNames);

    /// <summary>垃圾郵件，找法和 <see cref="Trash"/> 一樣。</summary>
    public static MailFolder? Junk(IReadOnlyList<MailFolder> all, FolderRules? rules = null) => Find(all, FolderRole.Junk, (rules ?? FolderRules.Default).JunkNames);

    private static MailFolder? Find(IReadOnlyList<MailFolder> all, FolderRole role, IReadOnlyList<string> names)
    {
        var tree = new Tree(all);
        return all.FirstOrDefault(f => f.Role == role && f.CanOpen)
            ?? names.Select(name => all.FirstOrDefault(f => f.CanOpen && f.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && tree.IsTop(f)))
                .FirstOrDefault(f => f is not null);
    }

    public static IReadOnlyList<FieldChoice> Choices(IReadOnlyList<MailFolder> all, FolderRules? rules = null)
    {
        var tree = new Tree(all, rules);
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
        private readonly FolderRules _rules;

        public Tree(IReadOnlyList<MailFolder> all, FolderRules? rules = null)
        {
            _rules = rules ?? FolderRules.Default;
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
            if (f.Role is FolderRole.Trash or FolderRole.Junk or FolderRole.Sent or FolderRole.Drafts or FolderRole.Virtual || _rules.IsHidden(f)) return true;
            return f.Role != FolderRole.Inbox && _rules.IsSystemName(f.Name) && IsTop(f);
        }

        // 主機有 INBOX. 前綴時，INBOX.Trash 的上層是收件夾，也算最上層
        public bool IsTop(MailFolder f) => ParentOf(f) is null or { Role: FolderRole.Inbox };
    }
}
