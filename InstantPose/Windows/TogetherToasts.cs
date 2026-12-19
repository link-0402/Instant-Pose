using Dalamud.Bindings.ImGui;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Plugin.Services;
using InstantPose.Together;

namespace InstantPose.Windows;

/// <summary>
/// A party and friends prompt (<see cref="TogetherDirectory"/>) as a Dalamud toast, in and out of GPose, with its answer on it: Join (Leave and
/// join while you are in a lobby) and Dismiss for an invite, Let in and Decline for a knock. It lasts as long as the prompt and closes itself
/// once the prompt is answered in the Together window or expires; closing the toast leaves the prompt in the window. Framework thread only.
/// </summary>
internal static class TogetherToasts
{
    public static void Show(INotificationManager notifications, Func<TogetherDirectory?> directory, Func<TogetherSession?> session, Action endGhost,
        PromptKind kind, string tag, string text, long lasts)
    {
        var toast = notifications.AddNotification(new Notification
        {
            Title = "GPose Together",
            Content = text,
            Type = NotificationType.Info,
            InitialDuration = TimeSpan.FromMilliseconds(lasts),
        });
        toast.DrawActions += _ => Draw(toast, directory(), session(), endGhost, kind, tag);
    }

    private static void Draw(IActiveNotification toast, TogetherDirectory? people, TogetherSession? lobby, Action endGhost, PromptKind kind, string tag)
    {
        if (toast.DismissReason != null)
            return;
        if (people == null || !people.IsOpen(kind, tag))
        {
            toast.DismissNow();
            return;
        }
        ImGui.PushID($"toast-{kind}-{tag}");
        if (kind == PromptKind.Invite)
        {
            if (ImGui.Button(lobby?.InLobby == true ? "Leave and join" : "Join"))
            {
                endGhost();
                people.AcceptInvite(tag);
                toast.DismissNow();
            }
            ImGui.SameLine();
            if (ImGui.Button("Dismiss"))
            {
                people.Dismiss(tag);
                toast.DismissNow();
            }
        }
        else
        {
            if (ImGui.Button("Let in"))
            {
                people.LetIn(tag);
                toast.DismissNow();
            }
            ImGui.SameLine();
            if (ImGui.Button("Decline"))
            {
                people.Decline(tag);
                toast.DismissNow();
            }
        }
        ImGui.PopID();
    }
}
