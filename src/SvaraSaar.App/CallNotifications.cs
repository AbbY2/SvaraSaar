using Microsoft.UI.Dispatching;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using SvaraSaar.Pipeline;

namespace SvaraSaar.App;

/// <summary>
/// Call notifications with buttons: "take notes?" offers Start notes and Not this meeting right in the notification,
/// so the question can be answered without finding the meeting bar; "was not noted" opens SvaraSaar. Uses Windows App
/// SDK app notifications; when they are not available, the plain tray balloon is used instead.
/// </summary>
internal sealed class CallNotifications : IDisposable
{
    private readonly DispatcherQueue _ui;
    private readonly AppHost _host;
    private readonly Action _open;
    private bool _consentShown;

    public CallNotifications(DispatcherQueue ui, AppHost host, Action open)
    {
        _ui = ui;
        _host = host;
        _open = open;
        try
        {
            if (AppNotificationManager.IsSupported())
            {
                AppNotificationManager.Default.NotificationInvoked += OnInvoked;
                AppNotificationManager.Default.Register();
                Available = true;
                Core.AppLog.Info("call notifications: Windows app notifications with buttons");
            }
            else
            {
                Core.AppLog.Info("call notifications: app notifications not supported here; using tray balloons");
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Core.AppLog.Error("app notifications unavailable; using tray balloons", e);
        }
    }

    /// <summary>False when Windows app notifications could not be set up (the caller falls back to the tray).</summary>
    public bool Available { get; }

    /// <summary>Show a call notice. Returns false when it could not be shown this way.</summary>
    public bool Show(SessionNotice notice, bool locked)
    {
        if (!Available)
        {
            return false;
        }

        var (title, message) = notice.Text(TimeZoneInfo.Local, _host.StartNotesShortcut);
        var builder = new AppNotificationBuilder();
        foreach (var (key, value) in CallToast.Arguments(CallToastAction.Open, notice))
        {
            builder.AddArgument(key, value);
        }

        builder.AddText(title).AddText(locked ? "Unlock SvaraSaar to see more." : message);
        if (notice.Kind == SessionNoticeKind.ConsentWaiting)
        {
            builder.AddButton(Button("Start notes", CallToastAction.StartNotes, notice))
                   .AddButton(Button("Not this meeting", CallToastAction.NotThisMeeting, notice))
                   .SetTag(CallToast.ConsentTag);
        }

        try
        {
            var shown = builder.BuildNotification();
            AppNotificationManager.Default.Show(shown);
            Core.AppLog.Info($"call notification shown: {notice.Kind} (id {shown.Id})");
            _consentShown |= notice.Kind == SessionNoticeKind.ConsentWaiting;
            return shown.Id != 0;
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            Core.AppLog.Error("could not show the call notification", e);
            return false;
        }
    }

    /// <summary>"Notes ready" for one conversation, with Open (the meeting) . Returns false when it could not be shown this way.</summary>
    public bool ShowNotesReady(long conversationId, string title, string message, bool locked)
    {
        if (!Available)
        {
            return false;
        }

        var id = conversationId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var notification = new AppNotificationBuilder()
            .AddArgument(CallToast.ActionKey, MeetingAction).AddArgument(MeetingKey, id)
            .AddText(title).AddText(locked ? "Unlock SvaraSaar to see it." : message)
            .AddButton(new AppNotificationButton("Open").AddArgument(CallToast.ActionKey, MeetingAction).AddArgument(MeetingKey, id))
            .BuildNotification();
        try
        {
            AppNotificationManager.Default.Show(notification);
            Core.AppLog.Info($"notes-ready notification shown for conversation {id} (id {notification.Id})");
            return notification.Id != 0;
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            Core.AppLog.Error("could not show the notes-ready notification", e);
            return false;
        }
    }

    private const string MeetingAction = "meeting";
    private const string MeetingKey = "conversation";

    /// <summary>Withdraw the "take notes?" notification once the question is no longer open (answered, or the call ended).</summary>
    public void Sync(SessionStatus? status)
    {
        if (_consentShown && status?.NeedsConsent != true)
        {
            _consentShown = false;
            _ = RemoveConsentAsync();
        }
    }

    private static async Task RemoveConsentAsync()
    {
        try
        {
            await AppNotificationManager.Default.RemoveByTagAsync(CallToast.ConsentTag);
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            Core.AppLog.Error("could not withdraw the call notification", e);
        }
    }

    private static AppNotificationButton Button(string text, CallToastAction action, SessionNotice notice)
    {
        var button = new AppNotificationButton(text);
        foreach (var (key, value) in CallToast.Arguments(action, notice))
        {
            button.AddArgument(key, value);
        }

        return button;
    }

    /// <summary>
    /// SvaraSaar was closed and Windows started it for a notification click: that click arrives as this launch's
    /// activation, not as <see cref="AppNotificationManager.NotificationInvoked"/>. Handle it the same way (Open goes
    /// to the meeting). Call once at start, after the window exists.
    /// </summary>
    public void HandleLaunchClick()
    {
        if (!Available)
        {
            return;
        }

        try
        {
            if (Microsoft.Windows.AppLifecycle.AppInstance.GetCurrent().GetActivatedEventArgs() is
                { Kind: Microsoft.Windows.AppLifecycle.ExtendedActivationKind.AppNotification, Data: AppNotificationActivatedEventArgs click })
            {
                Core.AppLog.Info("started by a notification click");
                OnInvoked(AppNotificationManager.Default, click);
            }
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            Core.AppLog.Error("could not read the notification click that started SvaraSaar", e);
        }
    }

    // Clicks arrive on a background thread; act on the UI thread, and only for the call the notification was shown for.
    private void OnInvoked(AppNotificationManager sender, AppNotificationActivatedEventArgs args)
    {
        var arguments = new Dictionary<string, string>(args.Arguments);
        if (arguments.GetValueOrDefault(CallToast.ActionKey) == MeetingAction &&
            long.TryParse(arguments.GetValueOrDefault(MeetingKey), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var meeting))
        {
            _ui.Enqueue("notes-ready click", () =>
            {
                _open();
                App.CurrentApp.OpenPage("Meetings", new MeetingLink(meeting));
            });
            return;
        }

        _ui.Enqueue(DispatcherQueuePriority.Normal, "call notification click", async () =>
        {
            switch (CallToast.Decide(arguments, _host.Session))
            {
                case CallToastAction.StartNotes:
                    await _host.ConfirmConsentAsync().ConfigureAwait(true);
                    _host.Events.Log("consent_from_notification", "Start notes");
                    break;
                case CallToastAction.NotThisMeeting:
                    await _host.DeclineMeetingAsync().ConfigureAwait(true);
                    _host.Events.Log("consent_from_notification", "Not this meeting");
                    break;
                default:
                    _open();
                    break;
            }
        });
    }

    public void Dispose()
    {
        if (Available)
        {
            AppNotificationManager.Default.NotificationInvoked -= OnInvoked;
            try
            {
                AppNotificationManager.Default.Unregister();
            }
            catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException)
            {
                Core.AppLog.Error("could not unregister app notifications", e);
            }
        }
    }
}
