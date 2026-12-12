using System;
using Resona.Models;
using Resona.Social;

namespace Resona;

// Discord Rich Presence pendant une session Ecoute a deux : la presence suit le son PARTAGE (le mien ou celui de l'ami),
// avec sa barre de progression, et plus de compteur quand rien ne joue ou quand c'est en pause.
public sealed partial class MainWindow
{
    private string? _discordTgUid;       // son annonce a Discord ("" = rien ne joue, null = rien envoye depuis le debut de la session)
    private bool _discordTgPaused;
    private long _discordTgStamp;        // Environment.TickCount64 du dernier envoi
    private double _discordTgPosSec;     // position annoncee a ce moment-la (secondes)

    private void SetDiscordTogetherControl(bool active)
    {
        _discordTgUid = null;
        if (App.DiscordRpc != null) App.DiscordRpc.TogetherControl = active;
    }

    /// <summary>
    /// Envoie la presence Discord du son partage. Appelee a chaque changement d'etat de la session et par le minuteur du lecteur :
    /// elle ne renvoie que si le son, la pause ou la position (deplacement dans la barre) a change, pour ne pas inonder Discord.
    /// </summary>
    private void UpdateDiscordTogether(bool force)
    {
        var rpc = App.DiscordRpc;
        if (rpc == null || !_togetherActive) return;
        try
        {
            var svc = ListenService.Instance;
            var cur = svc.Current;
            string uid = cur?.Uid ?? "";
            bool paused = cur == null || svc.IsPaused;
            double pos = cur == null ? 0.0 : Math.Min(cur.DurMs / 1000.0, svc.PositionMs / 1000.0);
            long now = Environment.TickCount64;

            bool changed = force || uid != _discordTgUid || paused != _discordTgPaused;
            if (!changed && !paused && now - _discordTgStamp >= 4000)
            {
                // Deplacement dans la barre (par moi ou par l'ami) : la position reelle s'ecarte de celle que Discord extrapole.
                double expected = _discordTgPosSec + (now - _discordTgStamp) / 1000.0;
                changed = Math.Abs(pos - expected) > 2.5;
            }
            if (!changed) return;

            _discordTgUid = uid;
            _discordTgPaused = paused;
            _discordTgStamp = now;
            _discordTgPosSec = pos;

            if (cur == null)
            {
                rpc.UpdatePresence(null, false, together: true);   // rien ne joue : presence "inactif", sans compteur
                return;
            }
            Track shown = TogetherTrackFor(cur);
            // Pochette d'un son de l'ami : recherche en ligne seulement, jamais envoyee sur un hebergeur d'images a sa place.
            rpc.UpdatePresence(shown, !paused, TimeSpan.FromSeconds(pos), together: true, allowUpload: svc.IsMine(cur));
        }
        catch (Exception ex) { try { System.Diagnostics.Debug.WriteLine(ex.ToString()); } catch { } }
    }
}
