using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using BetterMail.App;
using BetterMail.Core;

internal static partial class Program
{
    private static async Task CheckFolderNavigationAsync(string output)
    {
        var vm = new MainWindowViewModel(null, output, _ => { }, _ => { }, null);
        var mailbox = new Mailbox("work", "team@example.test", "Support");
        vm.Mailboxes.Add(mailbox);
        await vm.InitializeAsync();
        vm.Folders.Add(new(new(mailbox.Id, "first", "Projects", 0, 0), mailbox.DisplayName));
        vm.Folders.Add(new(new(mailbox.Id, "second", "Invoices", 0, 0, ParentProviderId: "first"), mailbox.DisplayName));
        vm.FolderGroups.Add(new(mailbox, MainWindowViewModel.BuildFolderTree(vm.Folders)));
        var window = new MainWindow { DataContext = vm, Width = 1440, Height = 820,
            WindowDecorations = WindowDecorations.None, WindowStartupLocation = WindowStartupLocation.Manual, Position = new(0, 0) };
        var search = window.FindControl<TextBox>("FolderSearch")!;
        var matches = window.FindControl<ListBox>("FolderMatches")!;
        try
        {
            window.Show();
            window.Activate();
            // Xvfb uses pointer focus. Keep it within the window even at phone width.
            await Input("move", "none", "40", "200");
            var chooseChild = true;
            foreach (var width in new[] { 1420, 900, 390, 720, 1200, 1920 })
            {
                window.Width = width;
                await Task.Delay(350);
                await Input("y", "Control_L");
                if (!search.IsFocused || !search.IsEffectivelyVisible)
                    throw new InvalidOperationException($"Ctrl+Y failed at {width}.");
                await Input("z");
                await Input("Return");
                if (!window.FindControl<TextBlock>("NoFolderMatches")!.IsEffectivelyVisible)
                    throw new InvalidOperationException("Empty result state missing.");
                await Input("Escape");
                await Input("p");
                if (matches.ItemCount != 2 || matches.SelectedIndex != 0)
                    throw new InvalidOperationException($"Expected two results at {width}, got {matches.ItemCount} for '{search.Text}'.");
                if (chooseChild) await Input("Down");
                await Input("Return");
                if (!vm.Folders[chooseChild ? 1 : 0].IsSelected || !window.FindControl<ListBox>("MessageList")!.IsFocused)
                    throw new InvalidOperationException($"Incorrect folder or focus at {width}.");
                chooseChild = !chooseChild;
            }
            Console.WriteLine("Folder navigation passed at wide, compact and phone widths.");
        }
        finally { window.Close(); }

        static async Task Input(string key, string modifier = "none", params string[] coordinates)
        {
            var start = new ProcessStartInfo("python3")
                { ArgumentList = { "tools/BetterMail.UiPreview/input.py", modifier, key } };
            foreach (var coordinate in coordinates) start.ArgumentList.Add(coordinate);
            using var process = Process.Start(start)!;
            await process.WaitForExitAsync();
            if (process.ExitCode != 0) throw new InvalidOperationException("Input injection failed.");
            await Task.Delay(150);
        }
    }
}
