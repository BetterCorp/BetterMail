using BetterMail.App;
using BetterMail.Core;

namespace BetterMail.Tests;

public sealed class FolderNavigationTests
{
    private static MainWindowViewModel CreateModel() =>
        new(null, Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString()), _ => { }, _ => { }, null);

    [Fact]
    public void MatchesUseMailboxAndParentPathAndPreferFolderName()
    {
        var vm = CreateModel();
        var support = new Mailbox("work", "team@example.test", "Support", IsShared: true);
        var personal = new Mailbox("work", "alex@example.test", "Alex");
        vm.Mailboxes.Add(support);
        vm.Mailboxes.Add(personal);
        foreach (var mailbox in vm.Mailboxes)
        {
            vm.Folders.Add(new(new(mailbox.Id, "child", "Invoices", 0, 0, ParentProviderId: "root"), mailbox.DisplayName));
            vm.Folders.Add(new(new(mailbox.Id, "root", mailbox == support ? "Projects" : "Home", 0, 0), mailbox.DisplayName));
        }
        var result = Assert.Single(vm.FindFolders(" TEAM@   proJ inv "));
        Assert.Equal("team@example.test · Projects / Invoices", result.Location);
        Assert.Same(result.Item, Assert.Single(vm.FindFolders("Support invoices")).Item);
        Assert.Equal("Projects", vm.FindFolders("proj").First().Item.DisplayName);
        Assert.Equal(2, vm.FindFolders("inv").Count);
        Assert.Empty(vm.FindFolders("team home"));
        Assert.Empty(vm.FindFolders("   "));
    }

    [Fact]
    public void IndexTracksRenamesReplacementsAndMissingParents()
    {
        var vm = CreateModel();
        var child = new MailFolderItem(new("m", "child", "Invoices", 0, 0, ParentProviderId: "root"), "Me");
        vm.Folders.Add(child);
        Assert.Equal("Invoices", vm.SearchFolderPath(child));
        vm.Folders.Add(new(new("m", "root", "Home", 0, 0), "Me"));
        Assert.Equal("Home/Invoices", vm.SearchFolderPath(child));
        vm.Folders[1].Update(vm.Folders[1].Folder with { DisplayName = "Work" }, "Me");
        Assert.Equal("Work/Invoices", vm.SearchFolderPath(child));
        vm.Folders[1] = new(new("m", "root", "New", 0, 0), "Me");
        Assert.Equal("New/Invoices", vm.SearchFolderPath(child));
        vm.Folders.Clear();
        Assert.Null(vm.FindFolder("m", "child"));
    }

    [Fact]
    public void CyclesRemainNavigableAndArchiveFilteringStaysMailboxScoped()
    {
        var vm = CreateModel();
        vm.Folders.Add(new(new("m", "a", "Alpha", 0, 0, ParentProviderId: "b"), "Me"));
        vm.Folders.Add(new(new("m", "b", "Beta", 0, 0, ParentProviderId: "a"), "Me"));
        vm.Folders.Add(new(new("m", "self", "Self", 0, 0, ParentProviderId: "self"), "Me"));
        vm.Folders.Add(new(new("other", "a", "Archive", 0, 0, "archive"), "Other"));
        vm.Folders.Add(new(new("other", "b", "Old", 0, 0, ParentProviderId: "a"), "Other"));
        var roots = MainWindowViewModel.BuildFolderTree(vm.Folders.Take(3));
        Assert.Equal(2, roots.Count);
        Assert.Empty(Assert.Single(roots[0].Children).Children);
        Assert.Empty(roots[1].Children);
        Assert.Equal("Beta/Alpha", vm.SearchFolderPath(vm.Folders[0]));
        vm.IncludeArchivedMailInSearch = true;
        Assert.Equal(6, vm.SearchFolderFilters.Count);
        vm.IncludeArchivedMailInSearch = false;
        Assert.Equal(4, vm.SearchFolderFilters.Count);
        Assert.DoesNotContain(vm.SearchFolderFilters, filter => filter.MailboxId == "other");
    }
}
