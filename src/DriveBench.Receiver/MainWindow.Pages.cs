using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace DriveBench.Receiver;

public partial class MainWindow
{
    private Grid PairHeading = null!;
    private TextBlock PairTitle = null!;
    private StackPanel PairHeadingBadge = null!;
    private ReceiverIcon PairMethodIcon = null!;
    private TextBlock PairMethod = null!;
    private Grid PairLayout = null!;
    private StackPanel PairInstructions = null!;
    private TextBlock PairTransportStep = null!;
    private TextBlock PairTransportHint = null!;
    private TextBlock PairComputer = null!;
    private TextBlock PairAdapter = null!;
    private Border QrRegion = null!;
    private StackPanel QrCard = null!;
    private Border QrFrame = null!;
    private Image PairQr = null!;
    private Border ExpiredCode = null!;
    private TextBlock QrCaption = null!;
    private Button CopyButton = null!;
    private Button RegenerateButton = null!;
    private TextBlock PairCopyStatus = null!;
    private Grid PairActions = null!;
    private Button CancelPairingButton = null!;
    private Button SavedPairButton = null!;
    private Border TrustWarning = null!;
    private ItemsControl TrustedPhones = null!;
    private StackPanel SavedPhonePages = null!;
    private Button PreviousPhones = null!;
    private TextBlock SavedPageNumber = null!;
    private Button NextPhones = null!;
    private Border EmptyPhones = null!;
    private Button EmptyPair = null!;
    private Button ReviewPhonesButton = null!;
    private TextBlock DiagnosticsSubtitle = null!;
    private TextBlock DiagnosticsOperation = null!;
    private Border ManagePhonesSection = null!;
    private TextBlock TrustStatus = null!;
    private Border HealthPhoneBadge = null!;
    private TextBlock HealthPhoneValue = null!;
    private TextBlock HealthPhoneDetail = null!;
    private Border HealthInputBadge = null!;
    private TextBlock HealthInputValue = null!;
    private TextBlock HealthInputDetail = null!;
    private Border HealthOutputBadge = null!;
    private TextBlock HealthOutputValue = null!;
    private TextBlock HealthOutputDetail = null!;
    private Button DiagnosticsButton = null!;
#if NATIVE_EXPERIMENT
    private Button? captureButton;
    private TextBlock? captureStatus;
    private void RefreshRecording()
    {
        if (captureButton == null || captureStatus == null) return;
        var rx = _receiver;
        bool recording = rx?.Recording == true;
        bool connected = rx?.View.Connected == true;
        captureButton.Content = recording ? connected ? "Stop and disconnect" : "Cancel recording" : "Start recording";
        captureButton.IsEnabled = rx != null && (recording || !connected && rx.CanRecord);
        SetText(captureStatus, rx == null ? "Start Receiver to record." :
            connected && !recording ? "Disconnect before starting a recording." : rx.RecordingStatus);
    }

    private void PrepareRecording(FrameworkElement content)
    {
        ConnectPageElement<Border>(content, "CapturePanel").Visibility = Visibility.Visible;
        captureStatus = ConnectPageElement<TextBlock>(content, "CaptureStatus");
        captureButton = ConnectPageElement<Button>(content, "CaptureButton");
        captureButton.Click += (_, _) => {
            try {
                if (_receiver is { } rx) {
                    if (rx.Recording) rx.StopRecording();
                    else rx.BeginRecording();
                }
                RefreshRecording();
            } catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) {
                MessageBox.Show(this, "Cannot create the recordings folder.", "DriveBench");
            }
        };
        ConnectPageElement<Button>(content, "CaptureFolder").Click += (_, _) => {
            try {
                var path = DriveBench.Transport.NativeReceiver.RecordingsFolder;
                System.IO.Directory.CreateDirectory(path);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute=true });
            } catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) {
                MessageBox.Show(this, "Cannot open the recordings folder.", "DriveBench");
            }
        };
        RefreshRecording();
    }
#endif
    private Button RestartButton = null!;
    private TextBlock HelpControllerStatus = null!;
    private UniformGrid AppearanceOptions = null!;
    private RadioButton DarkTheme = null!;
    private RadioButton LightTheme = null!;
    private RadioButton SystemTheme = null!;
    private TextBlock ConnectionSettingsStatus = null!;
    private TextBlock DiscoveryStatus = null!;
    private Button StopButton = null!;

    private bool _selectingSavedAppearance;

    // Detached templates own their name scopes. Register realized names with the window
    // as well, so automation and existing callers can resolve the same controls.
    private T ConnectPageElement<T>(FrameworkElement root, string name) where T : FrameworkElement
    {
        var element = (T)(root.FindName(name) ?? throw new InvalidOperationException($"Missing page element {name}."));
        RegisterName(name, element);
        return element;
    }

    private void EnsurePage(FrameworkElement page)
    {
        if (page is not ContentPresenter holder || holder.Content != null) return;
        var template = (DataTemplate)FindResource(holder.Name + "Content");
        var content = (FrameworkElement)template.LoadContent();
        switch (holder.Name)
        {
            case nameof(PairPanel):
                PairHeading = ConnectPageElement<Grid>(content, nameof(PairHeading));
                PairTitle = ConnectPageElement<TextBlock>(content, nameof(PairTitle));
                PairHeadingBadge = ConnectPageElement<StackPanel>(content, nameof(PairHeadingBadge));
                PairMethodIcon = ConnectPageElement<ReceiverIcon>(content, nameof(PairMethodIcon));
                PairMethod = ConnectPageElement<TextBlock>(content, nameof(PairMethod));
                PairLayout = ConnectPageElement<Grid>(content, nameof(PairLayout));
                PairInstructions = ConnectPageElement<StackPanel>(content, nameof(PairInstructions));
                PairTransportStep = ConnectPageElement<TextBlock>(content, nameof(PairTransportStep));
                PairTransportHint = ConnectPageElement<TextBlock>(content, nameof(PairTransportHint));
                PairComputer = ConnectPageElement<TextBlock>(content, nameof(PairComputer));
                PairAdapter = ConnectPageElement<TextBlock>(content, nameof(PairAdapter));
                QrRegion = ConnectPageElement<Border>(content, nameof(QrRegion));
                QrCard = ConnectPageElement<StackPanel>(content, nameof(QrCard));
                QrFrame = ConnectPageElement<Border>(content, nameof(QrFrame));
                PairQr = ConnectPageElement<Image>(content, nameof(PairQr));
                ExpiredCode = ConnectPageElement<Border>(content, nameof(ExpiredCode));
                QrCaption = ConnectPageElement<TextBlock>(content, nameof(QrCaption));
                CopyButton = ConnectPageElement<Button>(content, nameof(CopyButton));
                RegenerateButton = ConnectPageElement<Button>(content, nameof(RegenerateButton));
                PairCopyStatus = ConnectPageElement<TextBlock>(content, nameof(PairCopyStatus));
                PairActions = ConnectPageElement<Grid>(content, nameof(PairActions));
                CancelPairingButton = ConnectPageElement<Button>(content, nameof(CancelPairingButton));
                break;
            case nameof(TrustedPanel):
                SavedPairButton = ConnectPageElement<Button>(content, nameof(SavedPairButton));
                TrustWarning = ConnectPageElement<Border>(content, nameof(TrustWarning));
                TrustedPhones = ConnectPageElement<ItemsControl>(content, nameof(TrustedPhones));
                SavedPhonePages = ConnectPageElement<StackPanel>(content, nameof(SavedPhonePages));
                PreviousPhones = ConnectPageElement<Button>(content, nameof(PreviousPhones));
                SavedPageNumber = ConnectPageElement<TextBlock>(content, nameof(SavedPageNumber));
                NextPhones = ConnectPageElement<Button>(content, nameof(NextPhones));
                EmptyPhones = ConnectPageElement<Border>(content, nameof(EmptyPhones));
                EmptyPair = ConnectPageElement<Button>(content, nameof(EmptyPair));
                ReviewPhonesButton = ConnectPageElement<Button>(content, nameof(ReviewPhonesButton));
                ReviewPhonesButton.IsEnabled = false;
                ManagePhonesSection = ConnectPageElement<Border>(content, nameof(ManagePhonesSection));
                TrustStatus = ConnectPageElement<TextBlock>(content, nameof(TrustStatus));
                break;
            case nameof(HelpPanel):
#if NATIVE_EXPERIMENT
                PrepareRecording(content);
#endif
                HealthPhoneBadge = ConnectPageElement<Border>(content, nameof(HealthPhoneBadge));
                HealthPhoneValue = ConnectPageElement<TextBlock>(content, nameof(HealthPhoneValue));
                HealthPhoneDetail = ConnectPageElement<TextBlock>(content, nameof(HealthPhoneDetail));
                HealthInputBadge = ConnectPageElement<Border>(content, nameof(HealthInputBadge));
                HealthInputValue = ConnectPageElement<TextBlock>(content, nameof(HealthInputValue));
                HealthInputDetail = ConnectPageElement<TextBlock>(content, nameof(HealthInputDetail));
                HealthOutputBadge = ConnectPageElement<Border>(content, nameof(HealthOutputBadge));
                HealthOutputValue = ConnectPageElement<TextBlock>(content, nameof(HealthOutputValue));
                HealthOutputDetail = ConnectPageElement<TextBlock>(content, nameof(HealthOutputDetail));
                DiagnosticsSubtitle = ConnectPageElement<TextBlock>(content, nameof(DiagnosticsSubtitle));
                DiagnosticsOperation = ConnectPageElement<TextBlock>(content, nameof(DiagnosticsOperation));
                DiagnosticsButton = ConnectPageElement<Button>(content, nameof(DiagnosticsButton));
                RestartButton = ConnectPageElement<Button>(content, nameof(RestartButton));
                HelpControllerStatus = ConnectPageElement<TextBlock>(content, nameof(HelpControllerStatus));
                RenderHealth();
                break;
            case nameof(SettingsPanel):
                AppearanceOptions = ConnectPageElement<UniformGrid>(content, nameof(AppearanceOptions));
                DarkTheme = ConnectPageElement<RadioButton>(content, nameof(DarkTheme));
                LightTheme = ConnectPageElement<RadioButton>(content, nameof(LightTheme));
                SystemTheme = ConnectPageElement<RadioButton>(content, nameof(SystemTheme));
                ConnectionSettingsStatus = ConnectPageElement<TextBlock>(content, nameof(ConnectionSettingsStatus));
                DiscoveryStatus = ConnectPageElement<TextBlock>(content, nameof(DiscoveryStatus));
                StopButton = ConnectPageElement<Button>(content, nameof(StopButton));
                _selectingSavedAppearance = true;
                var appearance = _preferences.Theme == ReceiverTheme.Dark ? DarkTheme :
                    _preferences.Theme == ReceiverTheme.Light ? LightTheme : SystemTheme;
                appearance.IsChecked = true;
                _selectingSavedAppearance = false;
                UpdateStopAction(!_connectionBusy);
                break;
        }
        holder.Content = content;
        // Connect the visual now so actions that immediately focus a control
        // (the pairing copy button, for example) have a presentation source.
        holder.ApplyTemplate();
    }
}
