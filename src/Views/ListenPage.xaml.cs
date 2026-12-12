using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Resona.Models;
using Resona.Services;
using Resona.Social;

namespace Resona.Views;

/// <summary>Ligne de la file partagee affichee dans la page.</summary>
public sealed class ListenQueueRow
{
    public string Uid { get; set; } = "";
    public string Title { get; set; } = "";
    public string Sub { get; set; } = "";
    public string OwnerLabel { get; set; } = "";
    public Windows.UI.Text.FontWeight TitleWeight { get; set; } = Microsoft.UI.Text.FontWeights.Normal;
}

/// <summary>Ligne de la liste d'amis.</summary>
public sealed class FriendRow
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Sub { get; set; } = "";
    public Brush DotBrush { get; set; } = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x88, 0x88, 0x88));
    public string InviteText { get; set; } = "";
    public bool CanInvite { get; set; }
    public bool Online { get; set; }
}

/// <summary>Ligne de la carte Participants. Le ping change en cours de session : seule cette valeur est notifiee (le reste est fixe tant que la liste ne change pas).</summary>
public sealed class ParticipantRow : INotifyPropertyChanged
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Sub { get; set; } = "";
    public Brush DotBrush { get; set; } = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x3C, 0xC4, 0x6A));
    public string KickText { get; set; } = "";
    public Visibility KickVisibility { get; set; } = Visibility.Collapsed;

    private string _pingText = "";
    public string PingText { get => _pingText; set { if (_pingText == value) return; _pingText = value; Raise(nameof(PingText)); } }
    private string _pingTip = "";
    public string PingTip { get => _pingTip; set { if (_pingTip == value) return; _pingTip = value; Raise(nameof(PingTip)); } }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}

/// <summary>Demande d'ami ou invitation a ecouter recue. Key = "r:id" (demande) ou "i:id" (invitation).</summary>
public sealed class IncomingRow
{
    public string Key { get; set; } = "";
    public string Title { get; set; } = "";
    public string AcceptText { get; set; } = "";
    public string DeclineText { get; set; } = "";
}

/// <summary>Page "Ecoute a deux" : amis (serveur de presence), connexion par code d'invitation, file partagee, lecture synchronisee, signes.</summary>
public sealed partial class ListenPage : Page
{
    private readonly ListenService _svc = ListenService.Instance;
    private readonly FriendsService _friends = FriendsService.Instance;
    private readonly ObservableCollection<FriendRow> _friendRows = new();
    private readonly ObservableCollection<IncomingRow> _incomingRows = new();
    private readonly ObservableCollection<ParticipantRow> _participantRows = new();
    private string _participantsSig = "";
    private string _friendsSig = "";
    private readonly DispatcherQueueTimer _timer;
    // Vrai des le depart : les curseurs declenchent ValueChanged pendant le chargement du XAML, avant que tous les controles existent.
    private bool _loading = true;    // evite les boucles pendant l'initialisation des controles

    private static string T(string fr, string en) => Strings.Current.IsFr ? fr : en;

    public ListenPage()
    {
        InitializeComponent();
        // Un clic ailleurs que sur un champ (zone vide, texte...) sort du champ de saisie. Les boutons, curseurs, listes et autres champs gardent leur comportement.
        IsTabStop = true;
        AddHandler(PointerPressedEvent, new PointerEventHandler(Page_PointerPressed), true);
        FriendsList.ItemsSource = _friendRows;
        IncomingList.ItemsSource = _incomingRows;
        ParticipantsList.ItemsSource = _participantRows;
        _timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(500);
        _timer.Tick += (s, e) => Tick();


        Loaded += (s, e) =>
        {
            _svc.StateChanged += OnStateChanged;
            _friends.Changed += OnStateChanged;
            _svc.Notification += OnNotification;
            Strings.Current.PropertyChanged += OnStringsChanged;
            App.ThemeApplied += OnThemeApplied;
            ApplySliderTheme();
            _timer.Start();
            ApplyTexts();
            Refresh();
        };
        Unloaded += (s, e) =>
        {
            _svc.StateChanged -= OnStateChanged;
            _friends.Changed -= OnStateChanged;
            _svc.Notification -= OnNotification;
            Strings.Current.PropertyChanged -= OnStringsChanged;
            App.ThemeApplied -= OnThemeApplied;
            _timer.Stop();
        };
    }

    private void OnThemeApplied() => DispatcherQueue.TryEnqueue(ApplySliderTheme);

    private void Page_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (XamlRoot == null) return;
        if (FocusManager.GetFocusedElement(XamlRoot) is not (TextBox or PasswordBox)) return;
        for (DependencyObject? d = e.OriginalSource as DependencyObject; d != null; d = VisualTreeHelper.GetParent(d))
        {
            if (d is TextBox or PasswordBox or Microsoft.UI.Xaml.Controls.Primitives.ButtonBase
                or Microsoft.UI.Xaml.Controls.Primitives.RangeBase or ListViewBase or Expander) return;
        }
        Focus(FocusState.Programmatic);
    }

    private static readonly string[] SliderValueKeys = { "SliderTrackValueFill", "SliderTrackValueFillPointerOver", "SliderTrackValueFillPressed" };
    private static readonly string[] SliderTrackKeys = { "SliderTrackFill", "SliderTrackFillPointerOver", "SliderTrackFillPressed" };

    /// <summary>Curseurs : couleurs de l'app, sauf en theme blanc uni ou elles sont inversees (noir a gauche, blanc a droite).</summary>
    private void ApplySliderTheme()
    {
        bool white = App.IsPureWhiteTheme;
        foreach (string key in SliderValueKeys) SetPageBrush(key, white ? Windows.UI.Color.FromArgb(255, 0, 0, 0) : null);
        foreach (string key in SliderTrackKeys) SetPageBrush(key, white ? Windows.UI.Color.FromArgb(255, 255, 255, 255) : null);
    }

    private void SetPageBrush(string key, Windows.UI.Color? forced)
    {
        try
        {
            if (Resources[key] is not SolidColorBrush brush) return;
            if (forced.HasValue) { brush.Color = forced.Value; return; }
            if (Application.Current.Resources.TryGetValue(key, out object? o) && o is SolidColorBrush app) brush.Color = app.Color;
        }
        catch { }
    }

    private void OnStringsChanged(object? s, System.ComponentModel.PropertyChangedEventArgs e) => DispatcherQueue.TryEnqueue(() => { ApplyTexts(); Refresh(); });
    private void OnStateChanged() => DispatcherQueue.TryEnqueue(Refresh);

    private void OnNotification(string title, string text) => DispatcherQueue.TryEnqueue(() =>
    {
        NoticeBar.Severity = InfoBarSeverity.Success;
        NoticeBar.Title = title;
        NoticeBar.Message = text;
        NoticeBar.IsOpen = true;
    });

    // ---- Textes (suivent la langue de l'application) -----------------------------------------------------------------

    private void ApplyTexts()
    {
        _loading = true;
        TitleText.Text = T("Écoute ensemble", "Listen together");
        FriendsHeader.Text = T("Amis", "Friends");
        FriendsHint.Text = T(
            "Ajoute tes amis directement, sans serveur à configurer : donne-leur ton code d'ami (une seule fois), ils le collent et t'envoient une demande que tu acceptes. " +
            "Ensuite vous vous voyez en ligne et vous vous invitez en un clic. Les demandes, invitations et signes passent par des relais gratuits, chiffrés de bout en bout (les relais ne lisent rien). " +
            "L'audio et les fichiers ne passent jamais par eux : ils restent en direct entre vos PC.",
            "Add your friends directly, no server to set up: give them your friend code (just once), they paste it and send you a request that you accept. " +
            "Then you see each other online and invite each other in one click. Requests, invitations and nudges go through free relays, end-to-end encrypted (the relays can't read anything). " +
            "Audio and files never go through them: they stay direct between your PCs.");
        NameBox.Header = T("Ton pseudo", "Your name");
        NameBox.Text = _svc.Settings.Name;
        MyFriendCodeBox.Header = T("Ton code d'ami (à donner à tes amis, une seule fois)", "Your friend code (give it to your friends, just once)");
        CopyFriendCodeBtn.Content = T("Copier", "Copy");
        AddFriendBox.Header = T("Ajouter un ami : colle son code (il reçoit ta demande et l'accepte)", "Add a friend: paste their code (they receive your request and accept it)");
        AddFriendBtn.Content = T("Ajouter", "Add");
        IncomingHeader.Text = T("Demandes et invitations", "Requests and invitations");
        FriendsListHeader.Text = T("Mes amis", "My friends");
        DndCheck.Content = T("Ne pas déranger (ignorer invitations et signes)", "Do not disturb (ignore invitations and nudges)");
        DndCheck.IsChecked = _svc.Settings.DoNotDisturb;
        _friendsSig = "";
        DisconnectBtn.Content = T("Quitter la session", "Leave session");
        InviteMoreBtn.Content = T("Inviter un autre ami", "Invite another friend");
        _participantsSig = "";
        HelpTitleText.Text = T("Vous êtes connectés 🎧", "You are connected 🎧");
        HelpBodyText.Text = T(
            "Le son est diffusé en direct chez tous les participants (les fichiers restent sur le PC de leur propriétaire). Celui qui invite en premier est l'hôte : les autres se connectent à lui et il relaie tout. La carte Participants montre chacun avec son ping jusqu'à l'hôte ; l'hôte peut inviter d'autres amis pendant la session (jusqu'à " + ListenService.MaxMembers + " personnes) et exclure quelqu'un.\n" +
            "• Lance un son depuis ta bibliothèque comme d'habitude : il passe par le lecteur du bas. Lecture, pause, suivant et barre de progression sont synchronisés avec tous les participants.\n" +
            "• Ajoute des sons à la file (clic droit > Ajouter à la file d'attente) : elle est commune, tu la retrouves dans la page File d'attente.\n" +
            "• Quand la file est vide, ça continue avec les sons de la dernière personne qui a lancé ou passé un son.\n" +
            "• Option « Alterner les sons » (Réglages de cette page) : quand la file est vide, les sons s'enchaînent chacun son tour (le tien, puis celui du participant suivant, dans l'ordre d'arrivée…). La file commune reste prioritaire. L'activer ou la désactiver le fait pour tout le monde, et le Up next s'adapte. À ton arrivée, c'est le réglage de l'hôte qui s'applique.\n" +
            "• Clic droit sur un son > Réactions pour envoyer ❤️ 🔥 😂… à tous les participants.\n" +
            "• Volume, égaliseur et ducking restent les tiens : chacun règle son volume avec le curseur habituel du lecteur, et ton égaliseur / ton ducking ne s'appliquent que dans tes enceintes.\n" +
            "• Fondu enchaîné : si tu l'as activé (Paramètres > Traitement audio), le son suivant démarre un peu avant la fin et les deux se mélangent de la même façon chez tous. La durée est la plus longue choisie parmi les participants.\n" +
            "• Mode soirée et saut des silences : désactivés pour tout le monde à la connexion. Si l'un de vous les active, ils s'activent pour tous. En mode soirée, chacun analyse ses propres sons (tempo, temps de la grosse caisse) : le son suivant est calé sur le tempo du précédent et enchainé sur un temps, comme un DJ, et le mix est identique chez tous. Si le rythme n'est pas assez net, c'est un fondu fixe de 3 s. À la fin de la session, chacun retrouve ses réglages d'avant.\n" +
            "• Télécharger le son d'un participant : clic droit sur la pochette du lecteur (ou sur un son de la file commune) > Télécharger ce son. Le fichier est copié dans ton dossier de téléchargement (celui réglé dans Paramètres / page Téléchargement) avec ses métadonnées (titre, artiste, album, genre, année, pochette…) et apparaît dans ta bibliothèque. Son propriétaire doit d'abord l'autoriser (bulle Autoriser / Refuser) ; une bulle de progression s'affiche pendant le téléchargement. Ça marche aussi entre deux invités : le fichier transite alors par l'hôte (débit limité).\n" +
            "• Si un invité part, la session continue pour les autres et ses sons quittent la file. Si l'hôte part, la session se termine pour tous.\n• Quitter la session remet ta file d'attente habituelle.",
            "The sound is streamed live to every participant (files stay on their owner's PC unless you download one). Whoever invites first is the host: the others connect to them and they relay everything. The Participants card shows everyone with their ping to the host; the host can invite more friends during the session (up to " + ListenService.MaxMembers + " people) and remove someone.\n" +
            "• Play a track from your library as usual: it goes through the bottom player. Play, pause, skip and the progress bar are synced with all participants.\n" +
            "• Add tracks to the queue (right-click > Add to queue): it is shared, you will find it on the Queue page.\n" +
            "• When the queue is empty, playback continues with the tracks of whoever last started or skipped a track.\n" +
            "• \"Alternate tracks\" option (Settings on this page): when the queue is empty, tracks take turns (yours, then the next participant's, in the order they joined…). The shared queue keeps priority. Turning it on or off does it for everyone, and Up next follows. When you join, the host's setting applies.\n" +
            "• Right-click a track > Reactions to send ❤️ 🔥 😂… to all participants.\n" +
            "• Volume, equalizer and ducking stay yours: everyone sets their own volume with the usual player slider, and your equalizer / ducking only affect your own speakers.\n" +
            "• Crossfade: if you turned it on (Settings > Audio processing), the next track starts a little before the end and both tracks are mixed the same way for everyone. The length is the longest one chosen among the participants.\n" +
            "• Party mode and silence skipping: turned off for everyone when you connect. If one of you turns them on, they turn on for all. In party mode each of you analyses your own tracks (tempo, kick drum beats): the next track is matched to the tempo of the previous one and mixed in on a beat, like a DJ, and the mix is identical for everyone. If the rhythm is not clear enough, it is a fixed 3 s crossfade. When the session ends, everyone gets their previous settings back.\n" +
            "• Download a participant's track: right-click the player cover (or a track in the shared queue) > Download this track. The file is copied to your download folder (the one set in Settings / Download page) with its metadata (title, artist, album, genre, year, cover…) and shows up in your library. Its owner must approve it first (Allow / Decline bubble); a progress bubble is shown while it downloads. It also works between two guests: the file then goes through the host (limited speed).\n" +
            "• If a guest leaves, the session continues for the others and their tracks leave the queue. If the host leaves, the session ends for everyone.\n• Leaving the session brings back your usual queue.");
        SettingsHeader.Text = T("Réglages", "Settings");
        RemoteCheck.Content = T("Autoriser les autres participants à mettre en pause / passer mes sons", "Let other participants pause / skip my tracks");
        DelaySlider.Value = _svc.Settings.DelayMs;
        CalibSlider.Value = _svc.Settings.CalibrationMs;
        RemoteCheck.IsChecked = _svc.Settings.AllowRemoteControl;
        AlternateCheck.Content = T("Alterner les sons : un de chacun quand la file est vide", "Alternate tracks: one each when the queue is empty");
        UpdateSliderLabels();
        _loading = false;
    }

    private void UpdateSliderLabels()
    {
        if (DelaySlider == null || CalibSlider == null) return;
        DelayLabel.Text = T("Délai de synchro (à augmenter si ça saccade) : ", "Sync delay (raise it if audio stutters): ") + (int)DelaySlider.Value + " ms";
        CalibLabel.Text = T("Calage fin de ta sortie audio : ", "Fine output calibration: ") + (int)CalibSlider.Value + " ms";
    }

    // ---- Rafraichissement --------------------------------------------------------------------------------------------

    private void Refresh()
    {
        RefreshFriends();
        bool connected = _svc.IsConnected;
        StatusText.Text = string.IsNullOrEmpty(_svc.Status) ? _friends.Status : _svc.Status;
        SessionCard.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;
        ParticipantsCard.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;
        RefreshParticipants();
        bool wasLoading = _loading;
        _loading = true;   // mise a jour de la case sans declencher son gestionnaire
        AlternateCheck.IsChecked = _svc.AlternateMix;
        AlternateCheck.IsEnabled = connected;
        _loading = wasLoading;
        if (!connected) return;

        PeerText.Text = T("Connecté à ", "Connected to ") + (string.IsNullOrEmpty(_svc.PeerName) ? "…" : _svc.PeerName);
    }

    /// <summary>Carte Participants : une ligne par personne (moi compris) avec son ping jusqu'a l'hote ; l'hote peut exclure et inviter d'autres amis.</summary>
    private void RefreshParticipants()
    {
        if (!_svc.IsConnected)
        {
            if (_participantRows.Count > 0) _participantRows.Clear();
            _participantsSig = "";
            InviteMoreBtn.Visibility = Visibility.Collapsed;
            return;
        }
        bool host = _svc.IsHost;
        string selfId = _svc.Settings.SelfId;
        string hostId = _svc.HostId;
        var members = _svc.Members;

        ParticipantsHeader.Text = T("Participants", "Participants") + " (" + members.Count + "/" + ListenService.MaxMembers + ")";
        InviteMoreBtn.Visibility = host && members.Count < ListenService.MaxMembers ? Visibility.Visible : Visibility.Collapsed;

        string sig = (host ? "H" : "G") + hostId + "|" + (Strings.Current.IsFr ? "f" : "e") + "|" + string.Join(";", members.Select(m => m.Id + ":" + m.Name));
        bool rebuild = sig != _participantsSig;
        if (rebuild)
        {
            _participantsSig = sig;
            _participantRows.Clear();
            foreach (var m in members)
            {
                bool isSelf = m.Id == selfId;
                bool isHostRow = m.Id == hostId;
                var roles = new List<string>();
                if (isSelf) roles.Add(T("Toi", "You"));
                if (isHostRow) roles.Add(T("Hôte", "Host"));
                if (roles.Count == 0) roles.Add(T("Invité", "Guest"));
                _participantRows.Add(new ParticipantRow
                {
                    Id = m.Id,
                    Name = m.Name,
                    Sub = string.Join(" · ", roles),
                    KickText = T("Exclure", "Remove"),
                    KickVisibility = host && !isSelf ? Visibility.Visible : Visibility.Collapsed
                });
            }
        }

        // Pings : mis a jour sur place (sans recreer les lignes, donc sans perdre un clic en cours).
        for (int i = 0; i < members.Count && i < _participantRows.Count; i++)
        {
            var m = members[i];
            var row = _participantRows[i];
            if (m.Id == hostId)
            {
                row.PingText = "—";
                row.PingTip = T("Hôte de la session", "Session host");
                continue;
            }
            double rtt = _svc.RttOf(m.Id);
            var st = _svc.StatsOf(m.Id);   // hote seulement : audio envoye / abandonne vers cette personne
            bool slow = st?.Slow == true;
            row.PingText = (double.IsNaN(rtt) ? "…" : (int)Math.Round(rtt) + " ms") + (slow ? " ⚠" : "");
            string tip = T("Latence entre cette personne et l'hôte", "Latency between this person and the host");
            if (slow) tip = T("Connexion trop lente : le son saute chez cette personne (les autres ne sont pas touchés).", "Connection too slow: audio skips for this person (the others are not affected).");
            if (st.HasValue && st.Value.AudioSent + st.Value.AudioDropped > 0)
            {
                double pct = st.Value.AudioDropped * 100.0 / (st.Value.AudioSent + st.Value.AudioDropped);
                tip += "\n" + T("Audio perdu : ", "Audio lost: ") + pct.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + " %";
            }
            row.PingTip = tip;
        }
    }

    private async void KickMember_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id } || !_svc.IsHost) return;
        string name = _svc.NameOf(id);
        var dlg = new Helpers.AppContentDialog
        {
            XamlRoot = XamlRoot,
            Title = T("Exclure " + name + " ?", "Remove " + name + "?"),
            Content = T(name + " sera retiré de la session et ses sons quitteront la file. Les autres continuent d'écouter. Tu pourras de nouveau l'inviter.",
                        name + " will be removed from the session and their tracks will leave the queue. Everyone else keeps listening. You can invite them again."),
            PrimaryButtonText = T("Exclure", "Remove"),
            CloseButtonText = T("Annuler", "Cancel"),
            DefaultButton = ContentDialogButton.Close
        };
        if (await dlg.ShowAsync() == ContentDialogResult.Primary) _svc.KickMember(id);
    }

    /// <summary>"Inviter un autre ami" : amene la liste d'amis, où chaque ami en ligne a son bouton "Ajouter à la session".</summary>
    private void InviteMoreBtn_Click(object sender, RoutedEventArgs e) => FriendsCard.StartBringIntoView();

    private string OwnerName(string ownerId) => ownerId == _svc.Settings.SelfId ? T("Toi", "You") : _svc.NameOf(ownerId);

    private static string Fmt(double ms)
    {
        var t = TimeSpan.FromMilliseconds(Math.Max(0, ms));
        return $"{(int)t.TotalMinutes}:{t.Seconds:00}";
    }

    private void Tick()
    {
        if (!_svc.IsConnected) return;
        var (buf, dropped, under) = _svc.PlayerStats();
        RefreshParticipants();   // pings en direct
        double rtt = _svc.PeerRttMs;
        StatsText.Text = T("Latence ", "Latency ") + (double.IsNaN(rtt) ? "…" : (int)rtt + " ms")
            + T("  ·  Tampon ", "  ·  Buffer ") + (int)buf + " ms"
            + T("  ·  Trames ignorées ", "  ·  Dropped frames ") + dropped
            + T("  ·  Trous ", "  ·  Gaps ") + under;
    }

    // ---- Connexion ---------------------------------------------------------------------------------------------------

    private void ShowError(string message)
    {
        NoticeBar.Severity = InfoBarSeverity.Error;
        NoticeBar.Title = T("Oups", "Oops");
        NoticeBar.Message = message;
        NoticeBar.IsOpen = true;
    }

    private void NameBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        _svc.Settings.Name = string.IsNullOrWhiteSpace(NameBox.Text) ? Environment.UserName : NameBox.Text.Trim();
        _svc.SaveSettings();
        _friends.RefreshProfile();
    }

    private static void CopyText(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        var dp = new Windows.ApplicationModel.DataTransfer.DataPackage();
        dp.SetText(text);
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);
    }

    // ---- Amis (serveur de presence) ----------------------------------------------------------------------------------

    private static readonly SolidColorBrush DotOnline = new(Windows.UI.Color.FromArgb(255, 0x3C, 0xC4, 0x6A));
    private static readonly SolidColorBrush DotListening = new(Windows.UI.Color.FromArgb(255, 0x5B, 0x8D, 0xF0));
    private static readonly SolidColorBrush DotOffline = new(Windows.UI.Color.FromArgb(255, 0x88, 0x88, 0x88));
    private static readonly SolidColorBrush DotPending = new(Windows.UI.Color.FromArgb(255, 0xE0, 0xA0, 0x30));

    private void ShowInfo(string message)
    {
        NoticeBar.Severity = InfoBarSeverity.Success;
        NoticeBar.Title = "";
        NoticeBar.Message = message;
        NoticeBar.IsOpen = true;
    }

    private void RefreshFriends()
    {
        bool running = _friends.IsRunning;
        ServerBtn.Content = running ? T("Désactiver", "Turn off") : T("Activer", "Turn on");
        ServerStatusText.Text = _friends.Status;
        // Texte vide = on le retire du decor, sinon il ajoute un espace inutile au-dessus de la zone de creation du serveur.
        ServerStatusText.Visibility = string.IsNullOrEmpty(ServerStatusText.Text) ? Visibility.Collapsed : Visibility.Visible;
        FriendsBody.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        if (!running) { _friendsSig = ""; return; }

        MyFriendCodeBox.Text = _friends.MyFriendCode;
        var friends = _friends.GetFriends();
        var incoming = _friends.GetIncoming();
        bool inSession = _svc.IsConnected;

        // On ne reconstruit les listes que si leur contenu change (evite de recreer les boutons pendant un clic).
        string sig = (inSession ? "S" + string.Join(",", _svc.Members.Select(x => x.Id)) + (_svc.IsHost ? "H|" : "|") : "-|")
            + string.Join(";", friends.Select(f => $"{f.Id}:{f.Name}:{f.Confirmed}:{f.Online}:{f.Listening}"))
            + "|" + string.Join(";", incoming.Select(i => $"{i.Id}:{i.Name}:{i.IsInvite}"));
        if (sig == _friendsSig) return;
        _friendsSig = sig;

        _incomingRows.Clear();
        foreach (var i in incoming)
        {
            _incomingRows.Add(new IncomingRow
            {
                Key = (i.IsInvite ? "i:" : "r:") + i.Id,
                Title = i.IsInvite
                    ? i.Name + T(" t'invite à écouter ensemble 🎧", " invites you to listen together 🎧")
                    : i.Name + T(" veut t'ajouter en ami", " wants to add you as a friend"),
                AcceptText = i.IsInvite ? T("Rejoindre", "Join") : T("Accepter", "Accept"),
                DeclineText = T("Refuser", "Decline")
            });
        }
        IncomingPanel.Visibility = incoming.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        _friendRows.Clear();
        foreach (var f in friends)
        {
            string sub = !f.Confirmed && !f.Online ? T("Demande envoyée, en attente", "Request sent, waiting")
                       : inSession && _svc.Members.Any(x => x.Id == f.Id) ? T("Dans la session", "In the session")
                       : f.Listening ? T("En écoute", "Listening")
                       : f.Online ? T("En ligne", "Online")
                       : T("Hors ligne", "Offline");
            _friendRows.Add(new FriendRow
            {
                Id = f.Id,
                Name = f.Name,
                Sub = sub,
                DotBrush = !f.Confirmed && !f.Online ? DotPending : f.Listening ? DotListening : f.Online ? DotOnline : DotOffline,
                InviteText = inSession ? T("Ajouter à la session", "Add to session") : T("Écouter ensemble", "Listen together"),
                CanInvite = f.Online && (!inSession || (_svc.IsHost && !_svc.Members.Any(x => x.Id == f.Id) && _svc.Members.Count < ListenService.MaxMembers)),
                Online = f.Online
            });
        }
        NoFriendsText.Text = friends.Count == 0
            ? T("Aucun ami pour l'instant : donne ton code à un ami et ajoute le sien. Chacun doit ajouter l'autre.",
                "No friends yet: give your code to a friend and add theirs. Each of you must add the other.")
            : "";
        NoFriendsText.Visibility = friends.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ServerBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_friends.IsRunning) _friends.Stop();
        else _friends.Start();
        _friendsSig = "";
        RefreshFriends();
    }

    private void CopyFriendCodeBtn_Click(object sender, RoutedEventArgs e) => CopyText(MyFriendCodeBox.Text);

    private void AddFriendBtn_Click(object sender, RoutedEventArgs e)
    {
        string? err = _friends.AddFriend(AddFriendBox.Text);
        if (err != null) { ShowError(err); return; }
        AddFriendBox.Text = "";
        ShowInfo(T("Demande envoyée. Ton ami la reçoit dès qu'il est connecté (elle est renvoyée automatiquement).", "Request sent. Your friend gets it as soon as they are online (it is resent automatically)."));
    }

    private async void IncomingAccept_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string key } || key.Length < 3) return;
        string id = key.Substring(2);
        if (key.StartsWith("r:", StringComparison.Ordinal)) { _friends.AcceptRequest(id); return; }
        string? err = await _friends.AcceptInviteAsync(id);
        if (err != null) ShowError(err);
    }

    private void IncomingDecline_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string key } || key.Length < 3) return;
        string id = key.Substring(2);
        if (key.StartsWith("r:", StringComparison.Ordinal)) _friends.DeclineRequest(id);
        else _friends.DeclineInvite(id);
    }

    private async void FriendInvite_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id } btn) return;
        btn.IsEnabled = false;
        string? err = await _friends.InviteAsync(id);
        if (err != null) { ShowError(err); btn.IsEnabled = true; }
        else ShowInfo(T("Invitation envoyée : la connexion démarre dès que ton ami accepte.", "Invitation sent: the connection starts as soon as your friend accepts."));
    }

    private void FriendNudge_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id }) return;
        _friends.SendNudge(id);
        ShowInfo(T("Signe envoyé 👋", "Nudge sent 👋"));
    }

    private void FriendRemove_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string id }) _friends.RemoveFriend(id);
    }

    private void DndCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _svc.Settings.DoNotDisturb = DndCheck.IsChecked == true;
        _svc.SaveSettings();
    }

    private void DisconnectBtn_Click(object sender, RoutedEventArgs e) => _svc.Disconnect();

    // ---- Lecture / file ----------------------------------------------------------------------------------------------

    // L'ajout de sons et les reactions passent par le lecteur normal : clic droit sur un son > Ajouter a la file d'attente / Reactions.

    // ---- Reglages ----------------------------------------------------------------------------------------------------

    private void DelaySlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_loading) return;
        _svc.Settings.DelayMs = (int)DelaySlider.Value;
        _svc.SaveSettings();
        UpdateSliderLabels();
    }

    private void CalibSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_loading) return;
        _svc.Settings.CalibrationMs = CalibSlider.Value;
        _svc.SaveSettings();
        UpdateSliderLabels();
    }

    private void RemoteCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _svc.Settings.AllowRemoteControl = RemoteCheck.IsChecked == true;
        _svc.SaveSettings();
    }

    private void AlternateCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _svc.SetAlternateMix(AlternateCheck.IsChecked == true);   // option commune : l'ami la recoit aussi
    }
}
