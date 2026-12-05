using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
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
        TitleText.Text = T("Écoute à deux", "Listen together");
        FriendsHeader.Text = T("Amis", "Friends");
        FriendsHint.Text = T(
            "Avec un serveur de présence (un petit serveur gratuit chez Cloudflare), tes amis te retrouvent sans échanger de codes : " +
            "liste en ligne, invitation en un clic, signes. Une seule personne crée le serveur ; les autres n'ont qu'à coller son code d'ami dans la case ci-dessous. " +
            "L'audio ne passe jamais par ce serveur : il reste en direct entre vos deux PC.",
            "With a presence server (a small free server on Cloudflare), your friends find you without exchanging codes: " +
            "online list, one-click invitations, nudges. Only one person creates the server; the others just paste that person's friend code in the box below. " +
            "Audio never goes through this server: it stays direct between your two PCs.");
        ServerBox.Header = T("Rejoindre le serveur d'un ami : colle son code d'ami (ou l'adresse du serveur)", "Join a friend's server: paste their friend code (or the server address)");
        ServerBox.PlaceholderText = "RSF3-…";
        ServerBox.Text = _svc.Settings.PresenceUrl;
        SetupHeader.Text = T("Je n'ai pas de serveur : en créer un gratuitement (environ 2 minutes)", "I don't have a server: create one for free (about 2 minutes)");
        SetupIntro.Text = T(
            "Une seule personne du groupe fait ça, une seule fois. Resona installe le serveur à ta place sur ton compte Cloudflare (gratuit, sans carte bancaire) : " +
            "pas de Node.js, pas de ligne de commande.",
            "Only one person in the group does this, once. Resona installs the server for you on your Cloudflare account (free, no credit card): " +
            "no Node.js, no command line.");
        SetupStep1.Text = T("1. Crée un compte Cloudflare gratuit (ou connecte-toi si tu en as déjà un) :", "1. Create a free Cloudflare account (or sign in if you already have one):");
        CfSignupLink.Content = T("Ouvrir Cloudflare", "Open Cloudflare");
        CfSignupLink.NavigateUri = new Uri(CloudflareDeployer.SignupUrl);
        SetupStep2.Text = T(
            "2. Crée une clé d'accès : clique ci-dessous (les droits sont déjà cochés), puis « Continue to summary » > « Create Token », et copie la clé affichée :",
            "2. Create an access key: click below (the permissions are already ticked), then 'Continue to summary' > 'Create Token', and copy the key shown:");
        CfTokenLink.Content = T("Créer la clé d'accès", "Create the access key");
        CfTokenLink.NavigateUri = new Uri(CloudflareDeployer.TokenUrl);
        SetupStep3.Text = T(
            "3. Colle la clé ici, puis lance l'installation. Elle n'est utilisée que pendant l'installation et n'est jamais enregistrée :",
            "3. Paste the key here, then start the installation. It is only used during the installation and is never saved:");
        CfTokenBox.PlaceholderText = T("Clé d'accès Cloudflare", "Cloudflare access key");
        CfDeployBtn.Content = T("Créer mon serveur", "Create my server");
        MyFriendCodeBox.Header = T("Ton code d'ami (à donner à tes amis)", "Your friend code (give it to your friends)");
        CopyFriendCodeBtn.Content = T("Copier", "Copy");
        AddFriendBox.Header = T("Ajouter un ami : colle son code (il doit aussi ajouter le tien)", "Add a friend: paste their code (they must add yours too)");
        AddFriendBtn.Content = T("Ajouter", "Add");
        IncomingHeader.Text = T("Demandes et invitations", "Requests and invitations");
        FriendsListHeader.Text = T("Mes amis", "My friends");
        DndCheck.Content = T("Ne pas déranger (ignorer invitations et signes)", "Do not disturb (ignore invitations and nudges)");
        DndCheck.IsChecked = _svc.Settings.DoNotDisturb;
        _friendsSig = "";
        ConnectHeader.Text = T("Connexion manuelle (par codes)", "Manual connection (by codes)");
        ConnectHint.Text = T(
            "Connexion directe entre vos deux PC (rien ne passe par un serveur). Un des deux crée une invitation, l'autre colle le code et renvoie sa réponse. " +
            "Tes fichiers ne quittent ton PC que si ton ami en télécharge un (tu es prévenu) : sinon seul le son est envoyé en direct, sans être enregistré chez ton ami.",
            "Direct connection between your two PCs (nothing goes through a server). One of you creates an invitation, the other pastes the code and sends back a reply. " +
            "Your files only leave your PC if your friend downloads one (you are notified): otherwise only the live sound is sent, and it is not saved on your friend's side.");
        NameBox.Header = T("Ton pseudo", "Your name");
        NameBox.Text = _svc.Settings.Name;
        InviteBtn.Content = T("Inviter un ami", "Invite a friend");
        JoinBtn.Content = T("Rejoindre un ami", "Join a friend");
        InviteLabel.Text = T("1. Envoie ce code à ton ami :", "1. Send this code to your friend:");
        ReplyLabel.Text = T("2. Colle ici sa réponse :", "2. Paste their reply here:");
        CopyInviteBtn.Content = T("Copier", "Copy");
        ConnectBtn.Content = T("Connecter", "Connect");
        JoinLabel.Text = T("1. Colle ici le code reçu de ton ami :", "1. Paste the code from your friend here:");
        MakeReplyBtn.Content = T("Générer ma réponse", "Create my reply");
        MyReplyLabel.Text = T("2. Renvoie-lui ce code (la connexion démarre toute seule) :", "2. Send this code back (the connection starts by itself):");
        CopyReplyBtn.Content = T("Copier", "Copy");
        DisconnectBtn.Content = T("Quitter la session", "Leave session");
        HelpTitleText.Text = T("Vous êtes connectés 🎧", "You are connected 🎧");
        HelpBodyText.Text = T(
            "Le son est diffusé en direct chez vous deux (les fichiers restent sur le PC de leur propriétaire).\n" +
            "• Lance un son depuis ta bibliothèque comme d'habitude : il passe par le lecteur du bas. Lecture, pause, suivant et barre de progression sont synchronisés avec ton ami.\n" +
            "• Ajoute des sons à la file (clic droit > Ajouter à la file d'attente) : elle est commune, tu la retrouves dans la page File d'attente.\n" +
            "• Quand la file est vide, ça continue avec les sons de la dernière personne qui a lancé ou passé un son.\n" +
            "• Option « Alterner les sons » (Réglages de cette page) : quand la file est vide, les sons s'enchaînent un de chaque (le tien, puis celui de ton ami…). La file commune reste prioritaire. L'activer ou la désactiver le fait pour vous deux, et le Up next s'adapte. Elle est gardée d'une session à l'autre, mais si ton ami ne l'avait pas activée à la connexion, elle est désactivée pour tout le monde (jusqu'à ce que quelqu'un la réactive).\n" +
            "• Clic droit sur un son > Réactions pour envoyer ❤️ 🔥 😂… à ton ami.\n" +
            "• Volume, égaliseur et ducking restent les tiens : chacun règle son volume avec le curseur habituel du lecteur, et ton égaliseur / ton ducking ne s'appliquent que dans tes enceintes.\n" +
            "• Fondu enchaîné : si tu l'as activé (Paramètres > Traitement audio), le son suivant démarre un peu avant la fin et les deux se mélangent de la même façon chez vous deux. La durée est celle de la personne qui diffuse le son suivant.\n" +
            "• Mode soirée et saut des silences : désactivés pour vous deux à la connexion. Si l'un de vous les active, ils s'activent pour les deux. En mode soirée, chacun analyse ses propres sons (tempo, temps de la grosse caisse) : le son suivant est calé sur le tempo du précédent et enchainé sur un temps, comme un DJ, et le mix est identique chez vous deux. Si le rythme n'est pas assez net, c'est un fondu fixe de 3 s. À la fin de la session, chacun retrouve ses réglages d'avant.\n" +
            "• Télécharger un son de ton ami : clic droit sur la pochette du lecteur (ou sur un son de la file commune) > Télécharger ce son. Le fichier est copié dans ton dossier de téléchargement (celui réglé dans Paramètres / page Téléchargement) avec ses métadonnées (titre, artiste, album, genre, année, pochette…) et apparaît dans ta bibliothèque. Ton ami doit d'abord l'autoriser (bulle Autoriser / Refuser) ; une bulle de progression s'affiche pendant le téléchargement.\n" +
            "• Quitter la session remet ta file d'attente habituelle.",
            "The sound is streamed live to both of you (files stay on their owner's PC unless you download one).\n" +
            "• Play a track from your library as usual: it goes through the bottom player. Play, pause, skip and the progress bar are synced with your friend.\n" +
            "• Add tracks to the queue (right-click > Add to queue): it is shared, you will find it on the Queue page.\n" +
            "• When the queue is empty, playback continues with the tracks of whoever last started or skipped a track.\n" +
            "• \"Alternate tracks\" option (Settings on this page): when the queue is empty, tracks follow one each (yours, then your friend's…). The shared queue keeps priority. Turning it on or off does it for both of you, and Up next follows. It is kept between sessions, but if your friend did not have it on when you connect, it is turned off for everyone (until someone turns it on again).\n" +
            "• Right-click a track > Reactions to send ❤️ 🔥 😂… to your friend.\n" +
            "• Volume, equalizer and ducking stay yours: everyone sets their own volume with the usual player slider, and your equalizer / ducking only affect your own speakers.\n" +
            "• Crossfade: if you turned it on (Settings > Audio processing), the next track starts a little before the end and both tracks are mixed the same way for both of you. The length is the one of whoever streams the next track.\n" +
            "• Party mode and silence skipping: turned off for both of you when you connect. If one of you turns them on, they turn on for both. In party mode each of you analyses your own tracks (tempo, kick drum beats): the next track is matched to the tempo of the previous one and mixed in on a beat, like a DJ, and the mix is identical for both of you. If the rhythm is not clear enough, it is a fixed 3 s crossfade. When the session ends, everyone gets their previous settings back.\n" +
            "• Download a track from your friend: right-click the player cover (or a track in the shared queue) > Download this track. The file is copied to your download folder (the one set in Settings / Download page) with its metadata (title, artist, album, genre, year, cover…) and shows up in your library. Your friend must approve it first (Allow / Decline bubble); a progress bubble is shown while it downloads.\n" +
            "• Leaving the session brings back your usual queue.");
        SettingsHeader.Text = T("Réglages", "Settings");
        RemoteCheck.Content = T("Autoriser mon ami à mettre en pause / passer mes sons", "Let my friend pause / skip my tracks");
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
        ConnectCard.Visibility = connected ? Visibility.Collapsed : Visibility.Visible;
        SessionCard.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;
        bool wasLoading = _loading;
        _loading = true;   // mise a jour de la case sans declencher son gestionnaire
        AlternateCheck.IsChecked = _svc.AlternateMix;
        AlternateCheck.IsEnabled = connected;
        _loading = wasLoading;
        if (!connected) return;

        PeerText.Text = T("Connecté à ", "Connected to ") + (string.IsNullOrEmpty(_svc.PeerName) ? "…" : _svc.PeerName);
    }

    private string OwnerName(string ownerId) => ownerId == _svc.Settings.SelfId ? T("Toi", "You") : (string.IsNullOrEmpty(_svc.PeerName) ? "?" : _svc.PeerName);

    private static string Fmt(double ms)
    {
        var t = TimeSpan.FromMilliseconds(Math.Max(0, ms));
        return $"{(int)t.TotalMinutes}:{t.Seconds:00}";
    }

    private void Tick()
    {
        if (!_svc.IsConnected) return;
        var (buf, dropped, under) = _svc.PlayerStats();
        double rtt = _svc.Clock.RttMs;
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

    private async void InviteBtn_Click(object sender, RoutedEventArgs e)
    {
        JoinPanel.Visibility = Visibility.Collapsed;
        InvitePanel.Visibility = Visibility.Visible;
        MyCodeBox.Text = T("Création du code…", "Creating code…");
        InviteBtn.IsEnabled = false;
        try { MyCodeBox.Text = await _svc.CreateInviteAsync(); }
        catch (Exception ex) { MyCodeBox.Text = ""; ShowError(ex.Message); LogService.Write("Listen", ex, "Invitation"); }
        finally { InviteBtn.IsEnabled = true; }
    }

    private void ConnectBtn_Click(object sender, RoutedEventArgs e)
    {
        try { _svc.CompleteInvite(ReplyBox.Text); }
        catch (Exception ex) { ShowError(ex.Message); }
    }

    private void JoinBtn_Click(object sender, RoutedEventArgs e)
    {
        InvitePanel.Visibility = Visibility.Collapsed;
        JoinPanel.Visibility = Visibility.Visible;
    }

    private async void MakeReplyBtn_Click(object sender, RoutedEventArgs e)
    {
        MakeReplyBtn.IsEnabled = false;
        try
        {
            string reply = await _svc.AcceptInviteAsync(FriendCodeBox.Text);
            MyReplyBox.Text = reply;
            MyReplyLabel.Visibility = MyReplyRow.Visibility = Visibility.Visible;
        }
        catch (Exception ex) { ShowError(ex.Message); LogService.Write("Listen", ex, "Reponse"); }
        finally { MakeReplyBtn.IsEnabled = true; }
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
        ServerBox.IsEnabled = !running;
        ServerStatusText.Text = _friends.Status;
        // Texte vide = on le retire du decor, sinon il ajoute un espace inutile au-dessus de la zone de creation du serveur.
        ServerStatusText.Visibility = string.IsNullOrEmpty(ServerStatusText.Text) ? Visibility.Collapsed : Visibility.Visible;
        SetupExpander.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
        FriendsBody.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        if (!running) { _friendsSig = ""; return; }

        MyFriendCodeBox.Text = _friends.MyFriendCode;
        var friends = _friends.GetFriends();
        var incoming = _friends.GetIncoming();
        bool inSession = _svc.IsConnected;

        // On ne reconstruit les listes que si leur contenu change (evite de recreer les boutons pendant un clic).
        string sig = (inSession ? "S|" : "-|")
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
                       : f.Listening ? T("En écoute", "Listening")
                       : f.Online ? T("En ligne", "Online")
                       : T("Hors ligne", "Offline");
            _friendRows.Add(new FriendRow
            {
                Id = f.Id,
                Name = f.Name,
                Sub = sub,
                DotBrush = !f.Confirmed && !f.Online ? DotPending : f.Listening ? DotListening : f.Online ? DotOnline : DotOffline,
                InviteText = T("Écouter ensemble", "Listen together"),
                CanInvite = f.Online && !inSession,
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
        if (_friends.IsRunning)
        {
            _friends.Stop();
        }
        else
        {
            string? url = FriendsService.NormalizeUrl(ServerBox.Text);
            if (url == null) { ShowError(T("Adresse du serveur invalide.", "Invalid server address.")); return; }
            _svc.Settings.PresenceUrl = url;
            ServerBox.Text = url;
            _friends.Start();
        }
        _friendsSig = "";
        RefreshFriends();
    }

    private void CopyFriendCodeBtn_Click(object sender, RoutedEventArgs e) => CopyText(MyFriendCodeBox.Text);

    private void AddFriendBtn_Click(object sender, RoutedEventArgs e)
    {
        string? foreign = _friends.ForeignServer(AddFriendBox.Text);
        string? err = _friends.AddFriend(AddFriendBox.Text);
        if (err != null) { ShowError(err); return; }
        AddFriendBox.Text = "";
        string msg = T("Demande envoyée. L'ami apparaîtra en ligne dès qu'il t'aura ajouté aussi.", "Request sent. Your friend will show as online once they add you too.");
        if (foreign != null)
            msg += T(" Attention : cet ami utilise un autre serveur (" + foreign + ") : vous ne vous verrez pas en ligne tant que vous n'utilisez pas le même.",
                     " Warning: this friend uses another server (" + foreign + "): you won't see each other online until you use the same one.");
        ShowInfo(msg);
    }

    private async void CfDeployBtn_Click(object sender, RoutedEventArgs e)
    {
        string token = CfTokenBox.Password.Trim();
        if (token.Length < 20) { ShowError(T("Colle d'abord la clé d'accès Cloudflare (étape 2).", "Paste the Cloudflare access key first (step 2).")); return; }
        CfDeployBtn.IsEnabled = false;
        CfTokenBox.IsEnabled = false;
        CfProgress.Visibility = Visibility.Visible;
        SetupResultText.Text = "";
        try
        {
            var progress = new Progress<string>(s => SetupResultText.Text = s);   // cree sur le thread UI : les messages y reviennent
            string url = await CloudflareDeployer.DeployAsync(token, progress, System.Threading.CancellationToken.None);
            CfTokenBox.Password = "";
            _svc.Settings.PresenceUrl = url;
            ServerBox.Text = url;
            _friends.Start();
            SetupResultText.Text = "";
            ShowInfo(T("Serveur créé et activé ! Donne ton code d'ami à tes amis : il contient l'adresse du serveur, ils n'ont qu'à le coller.",
                       "Server created and turned on! Give your friend code to your friends: it contains the server address, they just have to paste it."));
        }
        catch (Exception ex)
        {
            SetupResultText.Text = "";
            ShowError(ex.Message);
            try { LogService.Write("Listen", ex, "Deploiement Cloudflare"); } catch { }
        }
        finally
        {
            CfProgress.Visibility = Visibility.Collapsed;
            CfDeployBtn.IsEnabled = true;
            CfTokenBox.IsEnabled = true;
            _friendsSig = "";
            RefreshFriends();
        }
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

    private void CopyInviteBtn_Click(object sender, RoutedEventArgs e) => CopyText(MyCodeBox.Text);
    private void CopyReplyBtn_Click(object sender, RoutedEventArgs e) => CopyText(MyReplyBox.Text);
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
