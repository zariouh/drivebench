using System.IO;
using System.Net;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using DriveBench.Receiver;
using DriveBench.Transport;

internal static class SavedPhoneWorkflow
{
    internal static void RunMatrix(string host)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/DriveBench.Receiver;component/Themes/Controls.xaml", UriKind.Relative)
        });
        Exception? failure = null;
        app.Startup += async (_, _) =>
        {
            try
            {
                await Matrix(Path.GetTempFileName(), true);
                await Matrix(host, false);
            }
            catch (Exception error) { failure = error; }
            finally { app.Shutdown(); }
        };
        app.Run();
        if (failure != null) throw new InvalidOperationException("Matrix failed", failure);
    }

    private static async Task Matrix(string host, bool broken)
    {
        var w = new MainWindow(new(null, null, null), true, host);
        w.Show();
        await w.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        object? Read(string name) => Field(name).GetValue(w);
        Task Work(string name) => (Task)Read(name)!;
        await Work("_openingTrust");
        await Work("_controllerStartup").WaitAsync(TimeSpan.FromSeconds(12));
        var store = (TrustedDeviceStore)Read("_trust")!;
        if (Read("_receiver") != null || !((RadioButton)w.FindName("UsbChoice")).IsChecked.GetValueOrDefault())
            throw new IOException("Expected an offline USB installation");
        void Edits(string phase)
        {
            if (!(bool)typeof(MainWindow).GetProperty("CanManage", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(w)!)
                throw new IOException("Management disabled at " + phase);
            var ids = Enumerable.Range(1, 4).Select(i => PersistentTrustChecks.Seed(store, "Synthetic")).ToArray();
            if (!store.RenamePhone(store.Revision, ids[0].Id, "Friendly") ||
                !store.ForgetPhone(store.Revision, ids[1].Id) ||
                !store.ForgetSelected(store.Revision, [ids[2].Id, ids[3].Id]) ||
                !TrustedDeviceStore.ReadUserPhones().Any(p => p.Id == ids[0].Id && p.Nickname == "Friendly") ||
                !store.ForgetAllPhones(store.Revision) || TrustedDeviceStore.ReadUserPhones().Length != 0)
                throw new IOException("Persistence failed at " + phase);
            Console.WriteLine("Verified edits and disk state during " + phase);
        }
        if (broken)
        {
            if (Read("_host") != null) throw new IOException("Invalid Host unexpectedly started");
            Edits("controller failure");
            await Close(w);
            return;
        }
        if (Read("_host") is not HostConnection { CanArm: true } original || !original.Status.Report.IsNeutral)
            throw new IOException("No automatic neutral Host");
        Edits("automatic offline startup");
        var loop = new ReceiverAdapter("fixture", IPAddress.Loopback, "Loopback", null);
        Task Listen() => (Task)Invoke(w, "QueueConnection", loop, false, false)!;
        var fence = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Field("_openingTrust").SetValue(w, fence.Task);
        var starting = Listen();
        if (starting.IsCompleted) throw new IOException("Start did not wait for trust");
        Edits("listener startup");
        fence.SetResult();
        await starting;
        if (Read("_receiver") is not RemoteReceiver { ListeningEndpoint: not null }) throw new IOException("No listener");
        Edits("listening");
        var gate = (SemaphoreSlim)Read("_controllerGate")!;
        async Task During(Func<Task> action, string phase)
        {
            await gate.WaitAsync();
            var work = action();
            try
            {
                if (work.IsCompleted) throw new IOException("Did not overlap " + phase);
                Edits(phase);
            }
            finally { gate.Release(); }
            await work;
        }
        await During(() => (Task)Invoke(w, "RetireLanForChangeAsync", false)!, "rebinding");
        await Listen();
        if (!ReferenceEquals(original, Read("_host")) || !original.Status.Report.IsNeutral ||
            Read("_receiver") is not RemoteReceiver { ListeningEndpoint: not null }) throw new IOException("Rebind lost Host");
        await During(() => (Task)Invoke(w, "StopByRequestAsync")!, "stop");
        if (Read("_host") != null || Read("_receiver") != null) throw new IOException("Stop incomplete");
        Edits("stopped");
        await Close(w);
    }

    public static void Run(string directory, string host)
    {
        if (Directory.Exists(directory)) throw new IOException("Expected a fresh isolated test directory.");
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/DriveBench.Receiver;component/Themes/Controls.xaml", UriKind.Relative)
        });
        Exception? failure = null;
        app.Startup += async (_, _) =>
        {
            try { await Exercise(directory, host); }
            catch (Exception error) { failure = error; }
            finally { app.Shutdown(); }
        };
        app.Run();
        if (failure != null) throw new InvalidOperationException("Saved phones workflow", failure);
    }

    private static async Task Exercise(string directory, string host)
    {
        var store = PersistentTrustChecks.IsolatedStore(directory);
        var phones = Enumerable.Range(1, 20).Select(_ => PersistentTrustChecks.Seed(store, "RMX3370")).ToArray();
        var window = Open(store, host);
        void Check(bool ok, string step)
        {
            if (!ok) throw new InvalidOperationException(step);
            Console.WriteLine("PASS " + step);
        }
        T Element<T>(string name) => (T)window.FindName(name);
        Button ActionButton(string name) => Descendants<Button>(Element<ItemsControl>("TrustedPhones"))
            .First(b => b.Content as string == name || AutomationProperties.GetName(b) == name);
        async Task Saved()
        {
            using var until = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            while ((bool)Field("_savingTrust").GetValue(window)!) await Task.Delay(20, until.Token);
            await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
        }

        async Task Bulk(bool cancel = false, Action? beforeConfirm = null)
        {
            var result = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void Next(string title, Action<ReceiverConfirmation> step)
            {
                window.Dispatcher.InvokeAsync(() =>
                {
                    ReceiverConfirmation? dialog = null;
                    try
                    {
                        dialog = window.OwnedWindows.OfType<ReceiverConfirmation>().Single(d => d.IsVisible);
                        if (dialog.Title != title) throw new InvalidOperationException("Unexpected dialog " + dialog.Title);
                        step(dialog);
                    }
                    catch (Exception error) { result.TrySetException(error); dialog?.Close(); }
                }, DispatcherPriority.ApplicationIdle);
            }
            Next("Review saved phones", review =>
            {
                var boxes = Descendants<CheckBox>(review).ToArray();
                if (boxes.Length != 21) throw new InvalidOperationException($"Expected Select all and 20 rows, got {boxes.Length}");
                Toggle(boxes[0]);
                Toggle(boxes[20]);
                if (boxes[0].IsChecked != false || boxes.Skip(1).Count(c => c.IsChecked == true) != 19)
                    throw new InvalidOperationException("Selection did not update.");
                Next("Forget selected phones?", confirmation =>
                {
                    beforeConfirm?.Invoke();
                    Click((Button)confirmation.FindName(cancel ? "Cancel" : "Accept"));
                    result.TrySetResult();
                });
                Click(Descendants<Button>(review).Single(b => b.Content as string == "Review removal (19)"));
            });
            Click(Element<Button>("ReviewPhonesButton"));
            await result.Task.WaitAsync(TimeSpan.FromSeconds(6));
            await Saved();
        }

        Check(Element<TextBlock>("SavedPageNumber").Text == "1 / 10", "twenty credentials rendered on ten pages without a listener or Host");
        Click(Element<Button>("NextPhones"));
        await Bulk(cancel: true);
        Check(store.ReviewPhones().Phones.Length == 20, "cancel leaves all credentials");
        var block = Path.Combine(directory, "trusted-devices.bin.tmp");
        Directory.CreateDirectory(block);
        await Bulk();
        Directory.Delete(block);
        Check(store.ReviewPhones().Phones.Length == 20 && Element<TextBlock>("ToastTitle").Text == "Changes weren’t saved",
            "blocked temporary file retains all trust with error toast");
        await using (var listener = store.CreateListener(new OutputSlot()))
        {
            listener.Start(IPAddress.Loopback, 0, 0);
            TestPhone? phone = null;
            await Bulk(beforeConfirm: () =>
            {
                phone = Task.Run(() => TestPhone.Connect(listener, phones[0].Secret, true, persistent: true,
                    deviceId: phones[0].Id)).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            });
            Check(store.ReviewPhones().Phones.Length == 20 && Element<TextBlock>("ToastTitle").Text == "Saved phones changed",
                "an authenticated connection during confirmation blocks removal");
            await phone!.DisposeAsync();
        }
        await Close(window);
        store = PersistentTrustChecks.IsolatedStore(directory);
        window = Open(store, host);
        Check(store.ReviewPhones().Phones.Length == 20, "cancellation, conflict and failed persistence survive reopening");
        for (int i = 0; i < 9; ++i) Click(Element<Button>("NextPhones"));
        await Bulk();
        Check(store.ReviewPhones().Phones.Single().Id == phones[19].Id && Element<ItemsControl>("TrustedPhones").Items.Count == 1 &&
            Element<StackPanel>("SavedPhonePages").Visibility == Visibility.Collapsed &&
            Element<TextBlock>("ToastTitle").Text == "19 saved phones removed" && Element<FrameworkElement>("ToastOverlay").IsVisible,
            "19 revoked via real WPF controls, one retained card, no pagination and exact success toast");
        await Close(window);
        store = PersistentTrustChecks.IsolatedStore(directory);
        window = Open(store, host);
        PersistentTrustChecks.VerifyCredentials(store, phones, 19);
        Check(store.ReviewPhones().Phones.Length == 1 && Element<ItemsControl>("TrustedPhones").Items.Count == 1 &&
            !Element<StackPanel>("SavedPhonePages").IsVisible, "reopened DPAPI store rejects all removed proofs and accepts the retained phone");

        void DialogAction(Action<ReceiverConfirmation> action)
        {
            window.Dispatcher.InvokeAsync(() => action(window.OwnedWindows.OfType<ReceiverConfirmation>().Single()), DispatcherPriority.ApplicationIdle);
        }
        DialogAction(dialog =>
        {
            Descendants<TextBox>(dialog).Single().Text = "Kept phone";
            Click(Descendants<Button>(dialog).Single(b => b.Content as string == "Save name"));
        });
        Click(ActionButton("Rename"));
        await Saved();
        Check(store.ReviewPhones().Phones.Single().Nickname == "Kept phone", "offline Rename");
        Invoke(window, "BeginController");
        await (Task)Field("_controllerStartup").GetValue(window)!;
        var initial = (HostConnection)Field("_host").GetValue(window)!;
        Check(initial.CanArm && initial.Status.Report.IsNeutral && Field("_receiver").GetValue(window) == null,
            "packaged dry-run Host ready and neutral before any listener");
        var adapter = new ReceiverAdapter("loop", IPAddress.Loopback, "Test", null);
        await (Task)Invoke(window, "QueueConnection", adapter, false, false)!;
        var live = (RemoteReceiver)Field("_receiver").GetValue(window)!;
        await using (var phone = await TestPhone.Connect(live, phones[19].Secret, true, persistent: true, deviceId: phones[19].Id))
        {
            await phone.Wait(() => live.View.Connected, "saved reconnect");
            Check(ReferenceEquals(initial, Field("_host").GetValue(window)), "saved TLS reconnect uses the same Host");
            await phone.Close();
            await phone.Wait(() => !live.View.Connected, "disconnected");
        }
        await (Task)Invoke(window, "StopByRequestAsync")!;
        await Saved();
        Element<RadioButton>("SavedPhonesButton").IsChecked = true;
        await Saved();
        DialogAction(d => Click((Button)d.FindName("Accept")));
        Click(ActionButton("Forget phone"));
        await Saved();
        Check(store.ReviewPhones().Phones.Length == 0, "individual removal after deliberate Stop");
        PersistentTrustChecks.Seed(store, "Phone A");
        PersistentTrustChecks.Seed(store, "Phone B");
        Invoke(window, "PopulateTrusted");
        DialogAction(d => Click((Button)d.FindName("Accept")));
        Click(Element<Button>("ForgetTrustedButton"));
        await Saved();
        await Close(window);
        using var final = PersistentTrustChecks.IsolatedStore(directory);
        Check(final.ReviewPhones().Phones.Length == 0, "offline Forget all committed to protected file");
    }

    private static MainWindow Open(TrustedDeviceStore store, string host)
    {
        var window = new MainWindow(new(null, null, null), false, host);
        Field("_trust").SetValue(window, store);
        window.Show();
        ((RadioButton)window.FindName("SavedPhonesButton")).IsChecked = true;
        window.UpdateLayout();
        return window;
    }
    private static FieldInfo Field(string name) => typeof(MainWindow).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!;
    private static object? Invoke(MainWindow w, string name, params object[] args) =>
        typeof(MainWindow).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(w, args);
    private static async Task Close(Window window)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Closed += (_, _) => done.TrySetResult();
        window.Close();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(12));
    }
    private static IEnumerable<T> Descendants<T>(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }
    private static void Click(Button button)
    {
        if (!button.IsEnabled) throw new InvalidOperationException("Disabled " + button.Name);
        typeof(Button).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(button, null);
    }
    private static void Toggle(CheckBox box) => typeof(CheckBox).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(box, null);
}
