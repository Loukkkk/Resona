using System;

namespace Resona.Social;

/// <summary>
/// Une liaison pair-a-pair avec un autre participant : la connexion WebRTC, l'horloge partagee avec lui et ce qu'on sait de lui.
/// Session a plusieurs (topologie en etoile) : l'hote a une liaison par invite, chaque invite une seule (vers l'hote).
/// </summary>
public sealed class PeerLink
{
    public PeerLink(ListenPeer peer, ClockSync clock)
    {
        Peer = peer;
        Clock = clock;
    }

    public ListenPeer Peer { get; }

    /// <summary>Decalage d'horloge avec ce participant (remote = local + OffsetMs).</summary>
    public ClockSync Clock { get; }

    /// <summary>Identifiant public et pseudo, connus a la reception de son "hello". Tant que l'identifiant est vide, la liaison est "en attente".</summary>
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>Ami pour qui l'invitation a ete creee (liaison en attente, cote hote). Null pour une connexion manuelle par codes.</summary>
    public string? PendingFor { get; set; }

    /// <summary>Version du protocole annoncee dans son "hello" (2 = ancienne version sans numero : session a 2 seulement).</summary>
    public int Protocol { get; set; } = 2;

    /// <summary>Dernier message recu de lui (Environment.TickCount64) : sert a detecter un participant disparu sans prevenir.</summary>
    public long LastRxTick;

    /// <summary>Statistiques cote hote : paquets audio envoyes a cette personne, et abandonnes parce que son lien etait trop lent (voir GroupHub.SendAudioTo).</summary>
    public long AudioSent;
    public long AudioDropped;
    /// <summary>Valeurs de AudioSent / AudioDropped au dernier point de stats ecrit dans le journal (pour n'ecrire que l'evolution), et date de ce point.</summary>
    public long StatSentMark;
    public long StatDroppedMark;
    public long StatTick;
    /// <summary>Son lien est actuellement trop lent : l'audio lui est abandonne (a lui seul).</summary>
    public volatile bool Slow;
    /// <summary>Derniere bulle "connexion trop lente" affichee a l'hote pour cette personne (Environment.TickCount64) : limite les repetitions.</summary>
    public long LastSlowToastTick;

    /// <summary>Vrai quand l'hote a decide d'exclure ce participant : sa deconnexion qui suit n'est alors ni une perte de connexion ni un depart volontaire.</summary>
    public volatile bool Kicked;

    public bool Identified => !string.IsNullOrEmpty(Id);
    public bool SupportsGroup => Protocol >= 3;
}
