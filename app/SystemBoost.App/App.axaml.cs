using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using System;

namespace SystemBoost.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var main = new MainWindow();
            desktop.MainWindow = main;
            desktop.ShutdownRequested += (_, _) => main.Shutdown();
            main.Opened += (_, _) => Services.Update.StartGuard.Reached();   // this start worked (crash-loop rollback)
            // Article 13: agreed to this version, or a newer one is not in force yet and "나중에" was chosen lately -> go;
            // no agreement on this PC -> agree first; a newer version -> show what changes (EulaDialog decides the words).
            switch (Services.Eula.Decision.Ask)
            {
                case Services.TermsRules.Ask.None or Services.TermsRules.Ask.Later: StartOnline(main); break;
                case Services.TermsRules.Ask.First: main.Opened += AskForAgreement; break;
                default: main.Opened += AskForChange; break;
            }
        }
        base.OnFrameworkInitializationCompleted();
    }

    // Asked over the main window, so a refusal closes through the normal exit path
    // and everything the app changed earlier still goes back.
    private async void AskForAgreement(object? sender, EventArgs e)
    {
        var main = (MainWindow)sender!;
        main.Opened -= AskForAgreement;
        if (!await new Pages.EulaDialog(consent: true).ShowDialog<bool>(main)) { main.Close(); return; }
        Services.Eula.Accept();
        StartOnline(main);
    }

    // A newer version of the agreement. Before its effective date "나중에" keeps the earlier agreement (it still binds);
    // from that day a "no" closes the app the normal way, so everything it changed goes back.
    private async void AskForChange(object? sender, EventArgs e)
    {
        var main = (MainWindow)sender!;
        main.Opened -= AskForChange;
        var decision = Services.Eula.Decision;
        var dialog = new Pages.EulaDialog(decision);
        await dialog.ShowDialog(main);
        switch (dialog.Result)
        {
            case Pages.EulaDialog.Answer.Agree: Services.Eula.Accept(); break;
            case Pages.EulaDialog.Answer.Later when decision.Ask != Services.TermsRules.Ask.Required: Services.Eula.Defer(); break;
            default: main.Close(); return;
        }
        StartOnline(main);
    }

    private static void StartOnline(MainWindow main)
    {
        Services.License.StartChecks();              // revoked keys off; subscriptions: next key (at start, every 6 h, on wake and network)
        Services.License.WatchPending();              // an order paid while the app was closed
        Services.Updater.Start();                     // direct-download builds: check GitHub Releases
        Services.Update.RemoteSwitches.Start();       // signed switches that turn a feature off (at most once a day)
        Services.Telemetry.Start(main.UsageNow);      // usage statistics, unless turned off in Settings
        Services.Support.Start();                     // replies to this PC's support tickets, only while one is open
        // The overclocking consent or withdrawal is also kept on a signed-in member's account (EULA Article 6-2(6)).
        // Signed out: nothing is sent. The local record in consents.json never waits for this or depends on it.
        Services.OcConsent.ServerRecord = (kind, version, gpu, app, withdraw) =>
            Services.Account.RecordConsentAsync(kind, version, gpu, app, withdraw);
    }
}
