using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LabelForge.App.ViewModels;
using LabelForge.App.Views;
using LabelForge.Core.Io;
using LabelForge.Core.Model;
using LabelForge.Core.Printing;

/// <summary>
/// What reaches the printer, and what can be sent again later: every check compares the
/// bytes a loopback printer received with the file, the preview values or the first run.
/// </summary>
internal static class PrintJobChecks
{
    public static void Run(MainWindow window, MainViewModel vm, string scratch, Action<string, object?, object?> check)
    {
        string dir = Path.Combine(scratch, "print-jobs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        DesignerViewModel d = vm.Designer;
        ViewerViewModel viewer = vm.Viewer;

        // The viewer: a legacy file leaves as it is on disk.
        vm.SelectedTab = MainViewModel.ViewerTab;
        string legacy = Path.Combine(dir, "legacy.zpl");
        byte[] legacyBytes = Encoding.Latin1.GetBytes("^XA^CI27^PW800^LL400^FO20,20^A0N,30,30^FDSão João^FS^XZ\n");
        File.WriteAllBytes(legacy, legacyBytes);
        viewer.OpenFile(legacy);
        Pump(400);
        byte[] received = Receive(viewer.NetworkPrinter, () => viewer.PrintCommand.ExecuteAsync(null));
        check("a Latin-1 file prints its own bytes", received.SequenceEqual(legacyBytes), true);
        check("a Latin-1 file whose code page matches raises no accent alert", viewer.HasErrors, false);
        Wait(viewer.SaveFileAsync(legacy));
        check("saving a Latin-1 file keeps its bytes", File.ReadAllBytes(legacy).SequenceEqual(legacyBytes), true);

        viewer.LoadZpl("^XA^PW800^LL400^FO20,20^A0N,30,30^FD##CIDADE##^FS^XZ");
        viewer.LoadCsvText("CIDADE\nSão Paulo\n");
        Pump(400);
        received = Receive(viewer.NetworkPrinter, () => viewer.PrintCommand.ExecuteAsync(null));
        check("an accent from a CSV is sent in the code page the printer reads",
            Encoding.UTF8.GetString(received), "^XA^PW800^LL400^FO20,20^A0N,30,30^FH_^FDS_C6o Paulo^FS^XZ");
        viewer.ClearCsvCommand.Execute(null);

        viewer.LoadZpl("^XA^FO20,20^A0N,30,30^FDone^FS^PQ2^XZ^XA^FO20,20^A0N,30,30^FDtwo^FS^PQ5^XZ");
        Pump(400);
        Receive(viewer.NetworkPrinter, () => viewer.PrintCommand.ExecuteAsync(null));
        check("the history counts the copies of every block", d.PrintLogs.ReadEntries()[0].Copies, 7);
        check("the viewer states the total before sending",
            FlyoutText(window, "PrintTotalText"), "Prints 7 labels, from 2 formats");

        // The designer: real jobs keep the markers, a test print fills them.
        vm.SelectedTab = MainViewModel.DesignerTab;
        string path = Path.Combine(dir, "label.lfl");
        File.WriteAllText(path, LabelDocumentJson.Serialize(Label("##PRODUTO##", copies: 10)));
        d.OpenLabelFile(path);
        Pump(400);
        byte[] first = Receive(d.NetworkPrinter, () => d.PrintCommand.ExecuteAsync(null));
        check("an ordinary print keeps the markers",
            Encoding.UTF8.GetString(first).Contains("^FD##PRODUTO##^FS", StringComparison.Ordinal), true);
        check("the designer states the total before sending", FlyoutText(window, "PrintTotalText"), "Prints 10 labels");
        check("the designer says the markers print as they are",
            FlyoutText(window, "PrintMarkersText").Contains("2 field(s)", StringComparison.Ordinal), true);

        d.IsTestPrint = true;
        string test = Encoding.UTF8.GetString(Receive(d.NetworkPrinter, () => d.PrintCommand.ExecuteAsync(null)));
        check("a test print sends the preview value, escaped for the printer",
            test.Contains("^FH_^FDPicanha Gr_C6o^FS", StringComparison.Ordinal), true);
        check("a test print leaves no marker or directive", test.Contains("##", StringComparison.Ordinal), false);
        d.LoadCsvText("PRODUTO;PESO\nFilé;1,2\nCostela;3,4\n");
        d.NextCsvRecordCommand.Execute(null);
        Pump(300);
        test = Encoding.UTF8.GetString(Receive(d.NetworkPrinter, () => d.PrintCommand.ExecuteAsync(null)));
        check("a test print sends the CSV record on show", test.Contains("^FDCostela^FS", StringComparison.Ordinal), true);
        check("the flyout names the record a test print uses",
            FlyoutText(window, "PrintMarkersText").Contains("data.csv", StringComparison.Ordinal), true);
        d.IsTestPrint = false;
        check("exporting the print job still keeps the markers",
            d.BuildPrintJob().Zpl.Contains("##PRODUTO##", StringComparison.Ordinal), true);

        // The history: the first job, after its file changed underneath.
        PrintLogEntry entry = d.PrintLogs.ReadEntries().Last(e => e.DocumentPath == path);
        File.WriteAllText(path, LabelDocumentJson.Serialize(Label("REPLACED", copies: 1)));
        var history = new PrintLogWindow(d);
        _ = history.ShowDialog(window);
        Pump(200);
        var entries = history.FindControl<ListBox>("EntriesList")!;
        entries.SelectedItem = entries.Items.OfType<PrintLogEntry>().Single(e => e.TimestampUtc == entry.TimestampUtc);
        Pump();
        check("the history states what a reprint sends",
            history.FindControl<TextBlock>("StatusLabel")!.Text!.StartsWith("Reprints 10 labels", StringComparison.Ordinal), true);
        received = Receive(d.NetworkPrinter, () =>
        {
            Click(history, "ReprintButton");
            return PumpUntil(() => d.PrintLogs.ReadEntries()[0].Source == "Reprint");
        }, entry.Printer);
        check("a reprint sends the first job byte for byte", received.SequenceEqual(first), true);
        PrintLogEntry again = d.PrintLogs.ReadEntries()[0];
        check("a reprint is logged with the same digest and count",
            (again.Source, again.Sha256, again.Copies), ("Reprint", entry.Sha256, entry.Copies));

        entries.SelectedItem = entries.Items.OfType<PrintLogEntry>().Single(e => e.TimestampUtc == entry.TimestampUtc);
        (double wide, double tall) = (history.Width, history.Height);
        foreach (string language in new[] { "pt-BR", "es", "en" })
        {
            d.SetLanguagePreference(language);
            foreach (bool minimum in new[] { false, true })
            {
                history.Width = minimum ? history.MinWidth : wide;
                history.Height = minimum ? history.MinHeight : tall;
                Pump(150);
                using (var frame = history.CaptureRenderedFrame())
                {
                    frame?.Save(Path.Combine(dir, $"history-{language}{(minimum ? "-minimum" : "")}.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
                }

                check($"the history fits in {language}, {(minimum ? "minimum" : "default")} size", Clipped(history), "");
            }
        }

        (history.Width, history.Height) = (wide, tall);
        Click(history, "ViewButton");
        PumpUntil(() => vm.SelectedTab == MainViewModel.ViewerTab).Wait(0);
        check("viewing a job shows what was printed, not the file as it is now",
            viewer.ZplText, Encoding.UTF8.GetString(first));
        history.Close();

        d.PrintLogs.Record("Designer", path, "tcp:127.0.0.1:9", 3, "^XA^FDnot kept^FS^XZ", keepZpl: false);
        history = new PrintLogWindow(d);
        _ = history.ShowDialog(window);
        Pump(200);
        entries = history.FindControl<ListBox>("EntriesList")!;
        entries.SelectedIndex = 0;
        Pump();
        check("a job whose ZPL was not kept cannot be reprinted from the file",
            history.FindControl<Button>("ReprintButton")!.IsEnabled, false);
        history.Close();
        Pump();
    }

    /// <summary>The buttons, check boxes and status that do not show all of their text.</summary>
    private static string Clipped(Window window) => string.Join("; ", window.GetVisualDescendants().OfType<Control>()
        .Where(c => c.IsEffectivelyVisible && c is Button or CheckBox or TextBlock { Name: "StatusLabel" })
        .Where(c => c.TranslatePoint(default, window) is not { } at || at.X < 0 || at.Y < 0
            || at.X + c.Bounds.Width > window.Bounds.Width || at.Y + c.Bounds.Height > window.Bounds.Height
            || (c is TextBlock && c.Bounds.Width < 120))
        .Select(c => $"{c.Name ?? c.GetType().Name} {c.Bounds}"));

    private static LabelDocument Label(string text, int copies)
    {
        var label = new LabelDocument { WidthMm = 100, HeightMm = 50, Dpmm = 8, TextEncoding = TextEncodingMode.Legacy850 };
        label.Print.Copies = copies;
        label.Elements.Add(new TextElement { X = 20, Y = 20, Text = text, FontHeightDots = 30 });
        label.Elements.Add(new TextElement { X = 20, Y = 80, Text = "##@SET_PRINTER(1)####PESO##", FontHeightDots = 30 });
        label.SampleValues["PRODUTO"] = "Picanha Grão";
        return label;
    }

    private static string FlyoutText(MainWindow window, string name)
    {
        var button = window.GetVisualDescendants().OfType<Button>()
            .Single(b => b.IsEffectivelyVisible && Equals(b.Content, "Print..."));
        var flyout = (Flyout)button.Flyout!;
        flyout.ShowAt(button);
        Pump();
        string text = ((Control)flyout.Content!).GetVisualDescendants().OfType<TextBlock>()
            .FirstOrDefault(t => t.Name == name && t.IsEffectivelyVisible)?.Text ?? "(not shown)";
        flyout.Hide();
        Pump();
        return text;
    }

    /// <summary>Everything a printer that never answers is sent by <paramref name="print"/>.</summary>
    private static byte[] Receive(NetworkPrinterViewModel printer, Func<Task> print, string? target = null)
    {
        int port = target is null ? 0 : int.Parse(target[(target.LastIndexOf(':') + 1)..]);
        using var listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        printer.Host = "127.0.0.1";
        printer.Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        printer.CheckBeforeSending = false;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        Task<byte[]> receive = Task.Run(async () =>
        {
            try
            {
                using TcpClient client = await listener.AcceptTcpClientAsync(deadline.Token);
                using var payload = new MemoryStream();
                await client.GetStream().CopyToAsync(payload, deadline.Token);
                return payload.ToArray();
            }
            catch (OperationCanceledException)
            {
                return [];
            }
        });
        Wait(print());
        Wait(receive);
        Pump();
        return receive.Result;
    }

    private static void Click(Window window, string button) =>
        window.FindControl<Button>(button)?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static Task PumpUntil(Func<bool> condition)
    {
        var timer = Stopwatch.StartNew();
        while (!condition() && timer.Elapsed < TimeSpan.FromSeconds(3))
        {
            Pump(20);
        }

        return Task.CompletedTask;
    }

    private static void Wait(Task task)
    {
        var timer = Stopwatch.StartNew();
        while (!task.IsCompleted && timer.Elapsed < TimeSpan.FromSeconds(15))
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }

        task.GetAwaiter().GetResult();
    }

    private static void Pump(int milliseconds = 100)
    {
        var timer = Stopwatch.StartNew();
        while (timer.ElapsedMilliseconds < milliseconds)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }
    }
}
