using System.ComponentModel;

using System.Runtime.CompilerServices;
using Resona;



namespace Resona.Models;



public class Strings : INotifyPropertyChanged

{

    public bool IsFr
    {
        get
        {
            var lang = App.Settings.Current.AppLanguage;
            if (string.IsNullOrEmpty(lang))
            {
                lang = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            }
            return lang == "fr";
        }
    }

    private static Strings? _current;

    
    public string MainWindow_Tooltip_Restore => IsFr ? "Restaurer" : "Restore";
    public string MainWindow_Tooltip_MiniPlayer => IsFr ? "Mini Lecteur" : "Mini Player";

    // Favoris
    public string CS_AddToFavorites => IsFr ? "Ajouter aux favoris" : "Add to favorites";
    public string CS_RemoveFromFavorites => IsFr ? "Retirer des favoris" : "Remove from favorites";
    public string MainWindow_Tooltip_Favorites => IsFr ? "Favoris" : "Favorites";

    // Presets d'egaliseur (flyout rapide de la PlayerBar)
    public string MainWindow_Tooltip_Equalizer => IsFr ? "Presets d'\u00e9galiseur" : "Equalizer presets";
    public string CS_EqualizerPresetsTitle => IsFr ? "Presets d'\u00e9galiseur" : "Equalizer presets";
    public string CS_OpenFullEqualizer => IsFr ? "Ouvrir l'\u00e9galiseur complet" : "Open full equalizer";

    // Parametres > Traitement audio : crossfeed
    public string SettingsPage_Header_Crossfeed => IsFr ? "Crossfeed (écoute au casque)" : "Crossfeed (headphone listening)";
    public string SettingsPage_Text_CrossfeedDesc => IsFr ? "Mélange légèrement les canaux gauche et droit, comme avec deux enceintes : moins fatigant au casque. À laisser désactivé sur des enceintes." : "Slightly blends the left and right channels, as with two speakers: less tiring on headphones. Leave it off when using speakers.";
    public string SettingsPage_Text_CrossfeedAmount => IsFr ? "Intensité" : "Intensity";

    // Parametres > Traitement audio : audio ducking
    public string SettingsPage_Header_Ducking => IsFr ? "Baisser la musique quand une application fait du son (ducking)" : "Lower the music when an app plays sound (ducking)";
    public string SettingsPage_Text_DuckingDesc => IsFr ? "Baisse automatiquement le volume de Resona d\u00e8s que l'application choisie \u00e9met du son (Discord, jeu, visio...), puis le remonte quand elle se tait." : "Automatically lowers Resona's volume as soon as the chosen app plays sound (Discord, game, video call...), then brings it back when it goes quiet.";
    public string SettingsPage_Text_DuckingApp => IsFr ? "Application \u00e0 surveiller" : "App to monitor";
    public string SettingsPage_Text_DuckingAppPlaceholder => IsFr ? "Choisir une application" : "Choose an app";
    public string SettingsPage_Text_DuckingRefresh => IsFr ? "Actualiser" : "Refresh";
    public string SettingsPage_Text_DuckingAppHint => IsFr ? "Seules les applications qui ont une session audio apparaissent : lance l'application, fais-lui jouer un son, puis actualise." : "Only apps with an audio session are listed: start the app, make it play a sound, then refresh.";
    public string SettingsPage_Text_DuckingReduction => IsFr ? "R\u00e9duction du volume" : "Volume reduction";
    public string SettingsPage_Text_DuckingSensitivity => IsFr ? "Sensibilit\u00e9 (seuil de d\u00e9tection)" : "Sensitivity (detection threshold)";
    public string SettingsPage_Text_DuckingMute => IsFr ? "Coupure totale (muet)" : "Total mute";
    public string SettingsPage_Text_DuckingMuteShort => IsFr ? "Muet" : "Mute";
    public string SettingsPage_Text_DuckingAttack => IsFr ? "Dur\u00e9e de la baisse" : "Lowering time";
    public string SettingsPage_Text_DuckingHold => IsFr ? "D\u00e9lai avant de remonter" : "Delay before restoring";
    public string SettingsPage_Text_DuckingRelease => IsFr ? "Dur\u00e9e de la remont\u00e9e" : "Restore time";
    public string SettingsPage_Text_DuckingCurve => IsFr ? "Pente (forme de la courbe)" : "Slope (curve shape)";
    public string SettingsPage_Text_DuckingCurveLinear => IsFr ? "Lin\u00e9aire" : "Linear";
    public string SettingsPage_Text_DuckingCurveSmooth => IsFr ? "Progressive (en S)" : "Smooth (S-curve)";
    public string SettingsPage_Text_DuckingCurveFast => IsFr ? "Rapide puis douce" : "Fast then gentle";

    // Parametres > Traitement audio : ignorer les silences au debut et a la fin des sons
    public string SettingsPage_Header_PartyMode => IsFr ? "Mode soir\u00e9e (encha\u00eenement intelligent)" : "Party mode (smart transitions)";
    public string SettingsPage_Text_PartyModeDesc => IsFr ? "Encha\u00eene les sons comme en soir\u00e9e : la transition vers le son suivant d\u00e9marre quelques secondes avant la fin du son en cours, m\u00eame s'il reste de l'audio, avec un fondu de dur\u00e9e fixe. Le son suivant d\u00e9marre \u00e0 son premier passage audible. Active d'office le fondu encha\u00een\u00e9 et le saut des silences, qui sont donc verrouill\u00e9s ci-dessous." : "Chains tracks like a party: the transition to the next track starts a few seconds before the current one ends, even if audio remains, using a fixed-length fade. The next track starts at its first audible moment. Automatically turns on crossfade and silence skipping, so they are locked below.";
    public string SettingsPage_Header_SkipSilence => IsFr ? "Ignorer les silences au d\u00e9but et \u00e0 la fin des sons" : "Skip silence at the start and end of tracks";
    public string SettingsPage_Text_SkipSilenceDesc => IsFr ? "Saute automatiquement les silences au d\u00e9but et \u00e0 la fin de chaque son. Les silences au milieu d'un son ne sont pas touch\u00e9s. Pris en compte \u00e0 partir du prochain son lanc\u00e9." : "Automatically skips the silence at the start and end of each track. Silence in the middle of a track is left untouched. Applies from the next track you play.";
public static Strings Current => _current ??= new Strings();



    public event PropertyChangedEventHandler? PropertyChanged;

    public string Dialog_StartWithWindowsTitle => IsFr ? "Démarrage avec Windows" : "Start with Windows";
    public string Dialog_StartWithWindowsContent => IsFr 
        ? "Le démarrage automatique de l'application vient d'être activé.\n\nAttention : Si vous déplacez l'application dans un autre dossier, n'oubliez pas de la relancer manuellement une fois depuis son nouvel emplacement avant d'éteindre votre PC. L'application mettra ainsi à jour son emplacement automatiquement pour que cette fonctionnalité continue de marcher !" 
        : "Automatic app startup has just been enabled.\n\nNote: If you move the application to another folder, do not forget to launch it manually once from its new location before turning off your PC. The app will automatically update its location so this feature keeps working!";

    public void NotifyLanguageChanged()
    {
        // Null property name triggers an update for all bindings to this object
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty)); PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("IsFr"));
    }



    public string CS_AIPromptDJ => IsFr ? "Tu es un DJ IA. Créer une playlist à partir de la Bibliothèque musicale locale fournie, selon la demande : '{0}'.\n\nRenvoie un objet JSON brut avec : 'playlist_name' (Le nom de la playlist) et 'track_ids' (Un tableau de TEXTE/STRINGS contenant UNIQUEMENT les 'id' des chansons sélectionnées. N'oublie pas les guillemets autour de chaque ID)." : "You are an AI DJ. Create a playlist from the provided local music library, based on the request: '{0}'.\n\nReturn a raw JSON object with: 'playlist_name' (The name of the playlist) and 'track_ids' (An array of TEXT/STRINGS containing ONLY the 'id' of the selected songs. Do not forget the quotes around each ID).";

    public string CS_AIPromptCleanup_Albums => IsFr ? "- Pour les albums: Supprimer les 'OST', 'Single', les noms de fichiers qui n'ont pas de sens, regrouper les mêmes albums sous leur vrai nom officiel.\n- Tu DOIS vérifier en ligne (recherche web) pour trouver les vrais noms d'albums et regrouper ceux qui sont similaires sous le même nom exact.\n" : "- For albums: Remove 'OST', 'Single', meaningless filenames, group identical albums under their true official name.\n- You MUST check online (web search) to find the true album names and group similar ones under the exact same name.\n";

    public string CS_AIPromptCleanup_Artists => IsFr ? "- Pour les artistes: 'Artist A feat. Artist B' doit devenir 'Artist A' uniquement (garde l'artiste principal).\n- Tu DOIS vérifier en ligne (recherche web) pour t'assurer que ce sont de vrais artistes et non des noms de chaînes YouTube ou des fautes de frappe.\n" : "- For artists: 'Artist A feat. Artist B' must become 'Artist A' only (keep the main artist).\n- You MUST check online (web search) to ensure these are real artists and not YouTube channel names or typos.\n";

    public string CS_AIPromptCleanup_Genres => IsFr ? "- Pour les genres: Essayer de déduire le genre d'après l'artiste et le titre.\n- Tu DOIS vérifier en ligne (recherche web) pour trouver le vrai genre de l'artiste/chanson.\n- Si tu ne trouves rien, ou que c'est trop obscur, n'invente pas un genre, renvoie le nom exact du genre 'Unknown' ou 'Inconnu'.\n- Essaie de normaliser les genres existants (ex: 'Pop/Rock' devient 'Pop Rock', 'Hip hop' devient 'Hip-Hop').\n- Tu dois absolument regrouper au maximum les genres, il ne doit pas y avoir 50 variantes de 'Pop'.\n" : "- For genres: Try to deduce the genre from the artist and title.\n- You MUST check online (web search) to find the true genre of the artist/song.\n- If you find nothing, or it's too obscure, do not invent a genre, return the exact genre name 'Unknown'.\n- Try to normalize existing genres (e.g. 'Pop/Rock' becomes 'Pop Rock', 'Hip hop' becomes 'Hip-Hop').\n- You must absolutely group genres as much as possible, there should not be 50 variants of 'Pop'.\n";

    public string CS_AIDialog_Step1 => IsFr ? "1. Copiez les instructions ci-dessous :" : "1. Copy the instructions below:";

    public string CS_AIDialog_Step2 => IsFr ? "2. Collez-les dans ChatGPT/Claude." : "2. Paste them into ChatGPT/Claude.";

    public string CS_AIDialog_Step3 => IsFr ? "3. Copiez la réponse (le bloc JSON) et collez-la ici :" : "3. Copy the response (the JSON block) and paste it here:";

    public string CS_AIDialog_CopyBtn => IsFr ? "Copier le prompt entier (Instructions + Liste)" : "Copy full prompt (Instructions + List)";

    public string CS_AIDialog_Copied => IsFr ? "Copié !" : "Copied!";

    public string CS_Page => IsFr ? "Page" : "Page";
    public string CS_AIDialog_Placeholder => IsFr ? "Collez ici la réponse au format JSON..." : "Paste the JSON response here...";

    public string CS_AIDialog_Wait => IsFr ? "Veuillez patienter" : "Please wait";

    public string CS_AIDialog_Analyzing => IsFr ? "Analyse en cours..." : "Analyzing...";

    public string CS_AIDialog_Success => IsFr ? "Succès" : "Success";

    public string CS_AIDialog_Updated => IsFr ? "Mise à jour réussie de {0} pistes." : "Successfully updated {0} tracks.";

    public string DownloadPage_Desc1 => IsFr ? "Télécharge de la musique depuis YouTube, SoundCloud, Bandcamp et + de 1700 sites.\n" : "Download music from YouTube, SoundCloud, Bandcamp and 1700+ sites.\n";

    public string DownloadPage_Desc2 => IsFr ? " et " : " and ";

    public string DownloadPage_Desc3 => IsFr ? " sont téléchargés automatiquement si nécessaire." : " are downloaded automatically if needed.";

    public string CS_Stats_ListeningHeader => IsFr ? "Écoute" : "Listening";
    public string CS_Stats_NoTracks => IsFr ? "Aucun morceau dans la Bibliothèque." : "No track in the library.";
    public string TrackInfo_Loading => IsFr ? "Chargement des informations..." : "Loading information...";
    public string TrackInfo_NoBio => IsFr ? "Aucune biographie disponible pour cet artiste." : "No biography available for this artist.";
    public string TrackInfo_Error => IsFr ? "Erreur lors du chargement des informations : {0}" : "Error loading information: {0}";
    public string CS_Stats_NoPlays => IsFr ? "Aucune écoute enregistrée pour l'instant. Lance un morceau pour voir les statistiques ici." : "No play recorded yet. Play a track to see statistics here.";
    public string CS_Stats_ArtistPlaysFormat => IsFr ? "{0} • {1} écoutes" : "{0} • {1} plays";
    public string DownloadPage_DescText1 => IsFr ? "Télécharge de la musique depuis YouTube, SoundCloud, Bandcamp et + de 1700 sites. " : "Download music from YouTube, SoundCloud, Bandcamp and 1700+ sites. ";
    public string DownloadPage_DescText2 => IsFr ? " et " : " and ";
    public string DownloadPage_DescText3 => IsFr ? " sont téléchargés automatiquement si nécessaire." : " are downloaded automatically if needed.";
    public string CS_Stats_Tracks => IsFr ? "morceaux" : "tracks";

    public string CS_Stats_Artists => IsFr ? "artistes" : "artists";

    public string CS_Stats_Albums => IsFr ? "albums" : "albums";

    public string CS_Stats_TotalDuration => IsFr ? "Durée totale" : "total duration";

    public string CS_Stats_Plays => IsFr ? "lectures" : "plays";

    public string CS_Stats_ListeningTime => IsFr ? "temps d'écoute" : "listening time";

    public string CS_Stats_MostPlayedTrack => IsFr ? "Morceau le plus écouté" : "Most played track";

    public string CS_Stats_TopArtists => IsFr ? "Top artistes" : "Top artists";

    public string CS_Stats_TopAlbums => IsFr ? "Top albums" : "Top albums";

    public string CS_Stats_PlaysSuffix => IsFr ? "{0} écoutes" : "{0} plays";

    public string FormatTracksCount(int count) => IsFr ? $"{count} morceau{(count > 1 ? "x" : "")}" : $"{count} track{(count != 1 ? "s" : "")}";
    public string FormatAlbumsCount(int count) => count == 0 ? (IsFr ? "Vide" : "Empty") : (IsFr ? $"{count} album{(count > 1 ? "s" : "")}" : $"{count} album{(count > 1 ? "s" : "")}");
    public string CS_Stats_TracksSuffix => IsFr ? "{0} morceaux" : "{0} tracks";

    public string CS_PagePrefix => IsFr ? "page" : "page";

    public string CS_AlbumsCount => IsFr ? "{0} albums" : "{0} albums";

    public string CS_ArtistsCount => IsFr ? "{0} artistes" : "{0} artists";

    public string CS_FoldersCount => IsFr ? "{0} dossiers" : "{0} folders";

    public string CS_GenresCount => IsFr ? "{0} genres" : "{0} genres";

    public string CS_Tooltip_TracksArtist => IsFr ? "Cliquer pour voir les morceaux de cet artiste" : "Click to view tracks by this artist";

    public string CS_Tooltip_TracksFolder => IsFr ? "Cliquer pour voir les morceaux de ce dossier" : "Click to view tracks in this folder";

    public string CS_Tooltip_TracksGenre => IsFr ? "Cliquer pour voir les morceaux de ce genre" : "Click to view tracks for this genre";





    public string CS_Ajouteruneplaylist => IsFr ? "Ajouter à une playlist" : "Add to playlist";

    public string CS_AlbumInconnu => IsFr ? "Album inconnu" : "Unknown album";
    public string CS_ArtisteInconnu => IsFr ? "Artiste inconnu" : "Unknown artist";
    public string CS_Album => IsFr ? "Album" : "Album";

    public string CS_Anne => IsFr ? "Année" : "Year";

    public string CS_Annuler => IsFr ? "Annuler" : "Cancel";

    public string CS_Appliquer => IsFr ? "Appliquer" : "Apply";

    public string CS_Artiste => IsFr ? "Artiste" : "Artist";

    public string CS_Aucunrsultat => IsFr ? "Aucun résultat" : "No result";

    public string CS_Autotag => IsFr ? "Autotag" : "Autotag";

    public string CS_Autotagdition => IsFr ? "Autotag - Édition" : "Autotag - Editing";

    public string CS_Changerlapochette => IsFr ? "Changer la pochette" : "Change cover";

    public string CS_Chercherenligne => IsFr ? "Chercher en ligne" : "Search online";

    public string CS_CherchersurGoogleIma => IsFr ? "Chercher sur Google Images" : "Search on Google Images";

    public string CS_Choisirunepochette => IsFr ? "Choisir une pochette" : "Choose a cover";

    public string CS_Enregistrerlesmodifi => IsFr ? "Enregistrer les modifications directement dans le fichier (écraser)" : "Save modifications directly to file (overwrite)";

    public string CS_Genre => IsFr ? "Genre" : "Genre";

    public string CS_Pages_AI_Annuler => IsFr ? "Annuler" : "Cancel";

    public string CS_Pages_AI_Appliquer => IsFr ? "Appliquer" : "Apply";

    public string CS_Piste => IsFr ? "Piste" : "Track";

    public string CS_RechercheAutotag => IsFr ? "Recherche Autotag..." : "Autotag Search...";

    public string CS_Rechercheencours => IsFr ? "Recherche en cours..." : "Searching...";

    public string CS_Rechercherunepochett => IsFr ? "Rechercher une pochette en ligne..." : "Search for cover online...";

    public string CS_Sauvegarder => IsFr ? "Sauvegarder" : "Save";

    public string CS_Services_Album => IsFr ? "Album" : "Album";

    public string CS_Services_Genre => IsFr ? "Genre" : "Genre";

    public string CS_Termederecherche => IsFr ? "Terme de recherche" : "Search term";

    public string CS_Titre => IsFr ? "Titre" : "Title";

    public string CS_Ajouterlafiledatten => IsFr ? "Ajouter à la file d'attente" : "Add to queue";

    public string CS_Voirlalbum => IsFr ? "Voir l'album" : "View album";

    public string CS_Voirlartiste => IsFr ? "Voir l'artiste" : "View artist";

    public string CS_Copierlesparoles => IsFr ? "Copier les paroles" : "Copy lyrics";

    public string CS_Recherche => IsFr ? "Recherche..." : "Searching...";
    public string CS_Settings => IsFr ? "Paramètres" : "Settings";
    public string CS_Library => IsFr ? "Bibliothèque" : "Library";
    public string CS_NoPlaylist => IsFr ? "Aucune playlist" : "No playlist";
    public string CS_ImportComplete => IsFr ? "Importation terminée" : "Import complete";
    public string CS_ImportCompleteDesc => IsFr ? "{0} playlist(s) importée(s) - {1} piste(s)." : "{0} playlist(s) imported - {1} track(s).";
    public string CS_Importing => IsFr ? "Importation en cours..." : "Importing...";
    public string CS_NewPlaylist => IsFr ? "Nouvelle playlist" : "New playlist";
    public string CS_MyPlaylist => IsFr ? "Ma Playlist" : "My Playlist";
    public string CS_Create => IsFr ? "Créer" : "Create";
    public string CS_Pages => IsFr ? "Page(s)" : "Page(s)";
    public string CS_Play => IsFr ? "Lire" : "Play";
    public string CS_Rename => IsFr ? "Renommer" : "Rename";
    public string CS_RemoveFromApp => IsFr ? "Retirer de l'application" : "Remove from app";
    public string CS_DeleteFilePermanently => IsFr ? "Supprimer le fichier définitivement" : "Delete file permanently";
    public string CS_DeleteTrackTitle => IsFr ? "Supprimer ce son ?" : "Delete this track?";
    
    public string SettingsPage_Text_DataCache => IsFr ? "Données & Cache" : "Data & Cache";
    public string SettingsPage_Text_ApplyMetadata => IsFr ? "Appliquer les métadonnées aux fichiers" : "Apply metadata to files";
    public string SettingsPage_Text_ApplyMetadataDesc => IsFr ? "Enregistre définitivement les tags et pochettes dans les fichiers originaux." : "Saves tags and covers permanently to the original files.";
    public string SettingsPage_Text_ApplyMetadataButton => IsFr ? "Appliquer" : "Apply";
    public string SettingsPage_Text_ClearCache => IsFr ? "Vider le cache" : "Clear cache";
    public string SettingsPage_Text_ClearCacheDesc => IsFr ? "Libère de l'espace en supprimant les pochettes et paroles mises en cache." : "Frees up space by deleting cached covers and lyrics.";
    public string SettingsPage_Text_ClearCacheButton => IsFr ? "Vider" : "Clear";
    
    public string CS_ClearCacheDialogTitle => IsFr ? "Vider le cache" : "Clear cache";
    public string CS_ClearCacheDialogCovers => IsFr ? "Pochettes" : "Covers";
    public string CS_ClearCacheDialogLyrics => IsFr ? "Paroles" : "Lyrics";
    public string CS_ClearCacheCustomLyrics => IsFr ? "Paroles personnalis\u00e9es (choisies ou modifi\u00e9es \u00e0 la main)" : "Custom lyrics (picked or edited by hand)";
    
    
    public string CS_ClearCacheNormalization => IsFr ? "Normalisation" : "Normalization";
    public string CS_ClearCacheVisuallyModified => IsFr ? "Tags modifiés visuellement" : "Visually modified tags";
    public string CS_ClearCacheAppSettings => IsFr ? "Paramètres de l'application" : "App settings";
    public string CS_ClearCacheAll => IsFr ? "Tout effacer (supprime le cache complet)" : "Clear all (deletes entire cache folder)";

    public string CS_RestartRequiredTitle => IsFr ? "Redémarrage requis" : "Restart required";
    public string CS_RestartRequiredBody => IsFr ? "Veuillez relancer l'application pour appliquer ces changements." : "Please restart the application to apply these changes.";
public string CS_ApplyMetadataDialogTitle => IsFr ? "Appliquer les métadonnées" : "Apply metadata";
    public string CS_ApplyMetadataDialogTags => IsFr ? "Tags (Titre, Artiste, etc.)" : "Tags (Title, Artist, etc.)";
    public string CS_ApplyMetadataDialogProgress => IsFr ? "Traitement en cours..." : "Processing...";
public string CS_DeleteTracksTitle => IsFr ? "Supprimer ces sons ?" : "Delete these tracks?";
    public string CS_DeleteTrackBody => IsFr ? "Choisissez comment supprimer ce son." : "Choose how to delete this track.";
    public string CS_DeleteTracksBody => IsFr ? "Choisissez comment supprimer ces {0} sons." : "Choose how to delete these {0} tracks.";
    public string CS_NowPlayingOptions => IsFr ? "Options du son en cours" : "Now playing options";
    public string CS_Delete => IsFr ? "Supprimer" : "Delete";
    public string CS_NoPlaylistInCategory => IsFr ? "Aucune playlist. Importez un fichier .m3u/.m3u8 ou créez une playlist manuellement." : "No playlist. Import an .m3u/.m3u8 file or create a playlist manually.";




    public string AlbumsPage_Text_Albums => IsFr ? "Albums" : "Albums";
    public string AlbumsPage_Text_NettoyageIA => IsFr ? "Nettoyage IA" : "AI Cleanup";
    public string AlbumsPage_Text_Rechercher => IsFr ? "Rechercher" : "Search";
    public string ArtistsPage_Text_Artistes => IsFr ? "Artistes" : "Artists";
    public string ArtistsPage_Text_NettoyageIA => IsFr ? "Nettoyage IA" : "AI Cleanup";
    public string ArtistsPage_Text_Rechercher => IsFr ? "Rechercher" : "Search";
    public string DownloadPage_Content_Coller => IsFr ? "Coller" : "Paste";
    public string DownloadPage_Content_Rechercher => IsFr ? "Rechercher" : "Search";
    public string DownloadPage_Text_AppliquerAutotag => IsFr ? "Appliquer Autotag" : "Apply Autotag";
    public string DownloadPage_Text_ArtisteTitreexDaftPu => IsFr ? "Artiste - Titre (ex: Daft Punk)" : "Artist - Title (e.g. Daft Punk)";
    public string DownloadPage_Text_Lasortiedeytdlpappar => IsFr ? "La sortie apparaîtra ici..." : "Output will appear here...";
    public string DownloadPage_Text_RechercheYouTube => IsFr ? "Recherche YouTube" : "YouTube Search";
    public string DownloadPage_Text_Tlcharger => IsFr ? "Télécharger" : "Download";
    public string DownloadPage_Text_Tlchargerdelamusique => IsFr ? "Téléchargement" : "Download";
    public string DownloadPage_Text_URL => IsFr ? "URL" : "URL";
    public string DownloadPage_Text_ffmpeg => IsFr ? "ffmpeg" : "ffmpeg";
    public string DownloadPage_Text_httpswwwyoutubecomwa => IsFr ? "https://www.youtube.com/watch?v=..." : "https://www.youtube.com/watch?v=...";
    public string DownloadPage_Text_ytdlp => IsFr ? "yt-dlp" : "yt-dlp";
    public string FoldersPage_Text_Dossiers => IsFr ? "Dossiers" : "Folders";
    public string FoldersPage_Text_Rechercher => IsFr ? "Rechercher" : "Search";
    public string GenresPage_Text_Genres => IsFr ? "Genres" : "Genres";
    public string GenresPage_Text_NettoyageIA => IsFr ? "Nettoyage IA" : "AI Cleanup";
    public string GenresPage_Text_Rechercher => IsFr ? "Rechercher" : "Search";
    public string GlobalSettings => IsFr ? "Paramètres globaux" : "Global Settings";
    public string LibraryPage_Content_1000morceaux => IsFr ? "1000 morceaux" : "1000 tracks";
    public string LibraryPage_Content_100morceaux => IsFr ? "100 morceaux" : "100 tracks";
    public string LibraryPage_Content_2000morceaux => IsFr ? "2000 morceaux" : "2000 tracks";
    public string LibraryPage_Content_300morceaux => IsFr ? "300 morceaux" : "300 tracks";
    public string LibraryPage_Content_500morceaux => IsFr ? "500 morceaux" : "500 tracks";
    public string LibraryPage_Content_50morceaux => IsFr ? "50 morceaux" : "50 tracks";
    public string LibraryPage_Content_Toutafficher => IsFr ? "Tout afficher" : "Show all";
    public string LibraryPage_Text_Ajoutrcentdabord => IsFr ? "Ajout récent en premier" : "Recently added first";
    public string LibraryPage_Text_Alatoire => IsFr ? "Aléatoire" : "Shuffle";
    public string LibraryPage_Text_AlbumAgtZ => IsFr ? "Album (A-Z)" : "Album (A-Z)";
    public string LibraryPage_Text_ArtisteAgtZ => IsFr ? "Artiste (A-Z)" : "Artist (A-Z)";
    public string LibraryPage_Text_BIBLIOTHQUE => IsFr ? "Bibliothèque" : "Library";
    public string LibraryPage_Text_Durecroissant => IsFr ? "Durée (croissant)" : "Duration (ascending)";
    public string LibraryPage_Text_Duredcroissant => IsFr ? "Durée (décroissant)" : "Duration (descending)";
    public string LibraryPage_Text_RechercherdanslaBIBL => IsFr ? "Rechercher dans la Bibliothèque" : "Search in library";
    public string LibraryPage_Text_TitreAgtZ => IsFr ? "Titre (A-Z)" : "Title (A-Z)";
    public string LibraryPage_Text_TrierArtiste => IsFr ? "Trier par Artiste" : "Sort by Artist";
    public string LibraryPage_ToolTipService_ToolTip_LectureAlatoire => IsFr ? "Lecture aléatoire" : "Shuffle playback";
    public string LibraryPage_ToolTipService_ToolTip_Trierlaliste => IsFr ? "Trier la liste" : "Sort list";
    public string LyricsPage_Text_Lancelalecturedunmor => IsFr ? "Lance la lecture d'un morceau pour voir les paroles." : "Play a track to see lyrics.";
    public string LyricsPage_Text_Paroles => IsFr ? "Paroles" : "Lyrics";
    public string MainWindow_Content_Albums => IsFr ? "Albums" : "Albums";
    public string MainWindow_Content_Artistes => IsFr ? "Artistes" : "Artists";
    public string MainWindow_Content_Bibliothque => IsFr ? "Bibliothèque" : "Library";
    public string MainWindow_Content_Dossiers => IsFr ? "Dossiers" : "Folders";
    public string MainWindow_Content_Filedattente => IsFr ? "File d'attente" : "Queue";
    public string MainWindow_Content_Genres => IsFr ? "Genres" : "Genres";
    public string MainWindow_Content_Playlists => IsFr ? "Playlists" : "Playlists";
    public string MainWindow_Content_Statistiques => IsFr ? "Statistiques" : "Statistics";
    public string MainWindow_Content_Tlchargement => IsFr ? "Téléchargement" : "Download";
    public string MainWindow_Text_000 => IsFr ? "0:00" : "0:00";
    public string MainWindow_Text_Aucunelecture => IsFr ? "Aucune lecture" : "No playback";
    public string MainWindow_Text_Resona => IsFr ? "Resona" : "Resona";
    public string MainWindow_Text_Paroles => IsFr ? "Paroles" : "Lyrics";
    public string MainWindow_ToolTipService_ToolTip_Modedelecturelecture => IsFr ? "Mode de lecture" : "Playback mode";

    public string OnboardingPage_Content_Choisirundossierdemu => IsFr ? "Choisir un dossier de musique" : "Choose a music folder";
    public string OnboardingPage_Content_Passercettetape => IsFr ? "Passer cette étape" : "Skip this step";
    public string OnboardingPage_Text_BienvenuedansAudioPl => IsFr ? "Bienvenue dans Resona" : "Welcome to Resona";
    public string OnboardingPage_Text_Pourcommencerchoisis => IsFr ? "Pour commencer, choisis un dossier contenant ta musique." : "To begin, choose a folder containing your music.";
    public string PlaylistDetailPage_Text_Toutlire => IsFr ? "Tout lire" : "Play all";
    public string PlaylistDetailPage_ToolTipService_ToolTip_Exporterm3u8 => IsFr ? "Exporter (.m3u8)" : "Export (.m3u8)";
    public string PlaylistDetailPage_ToolTipService_ToolTip_Renommer => IsFr ? "Renommer" : "Rename";
    public string PlaylistDetailPage_ToolTipService_ToolTip_Supprimer => IsFr ? "Supprimer" : "Delete";
    public string PlaylistsPage_Text_Ajoutrcent => IsFr ? "Ajout récent" : "Recently added";
    public string PlaylistsPage_Text_Gnreruneplaylistavec => IsFr ? "Générer avec l'IA" : "Generate with AI";
    public string PlaylistsPage_Text_Importerm3um3u8 => IsFr ? "Importer (.m3u, .csv...)" : "Import (.m3u, .csv...)";
    public string PlaylistsPage_Text_NomAgtZ => IsFr ? "Nom (A-Z)" : "Name (A-Z)";
    public string PlaylistsPage_Text_NomZgtA => IsFr ? "Nom (Z-A)" : "Name (Z-A)";
    public string PlaylistsPage_Text_Nombredesons => IsFr ? "Nombre de sons" : "Number of tracks";
    public string PlaylistsPage_Text_Nouvelleplaylist => IsFr ? "Nouvelle playlist" : "New playlist";
    public string PlaylistsPage_Text_Playlists => IsFr ? "Playlists" : "Playlists";
    public string PlaylistsPage_Text_TrierNom => IsFr ? "Trier par Nom" : "Sort by Name";
    public string PlaylistsPage_ToolTipService_ToolTip_Exporterm3u8 => IsFr ? "Exporter (.m3u8)" : "Export (.m3u8)";
    public string PlaylistsPage_ToolTipService_ToolTip_Renommer => IsFr ? "Renommer" : "Rename";
    public string PlaylistsPage_ToolTipService_ToolTip_Supprimer => IsFr ? "Supprimer" : "Delete";
    public string PlaylistsPage_ToolTipService_ToolTip_Toutlire => IsFr ? "Tout lire" : "Play all";
    public string PlaylistsPage_ToolTipService_ToolTip_Trierlesplaylists => IsFr ? "Trier les playlists" : "Sort playlists";
    public string QueuePage_Text_Filedattente => IsFr ? "File d'attente" : "Queue";
    public string SettingsLanguageDesc => IsFr ? "Change la langue de l'application" : "Change the application language";
    public string SettingsLanguageTitle => IsFr ? "Langue" : "Language";
    public string NowPlayingPage_Text_EnLecture => IsFr ? "En lecture" : "Now Playing";
    public string NowPlayingPage_Text_Artiste => IsFr ? "Artiste" : "Artist";
    public string SettingsPage_Toggle_AutoNowPlaying => IsFr ? "Ouvrir l'affichage de lecture automatiquement" : "Auto-open Now Playing view";
    public string SettingsPage_Text_AutoNowPlayingDesc => IsFr ? "Basculer sur la pochette en grand au lancement d'un titre." : "Switch to large cover view when playing a track.";
    public string SettingsPage_Content_128kbps => IsFr ? "128 kbps" : "128 kbps";
    public string SettingsPage_Content_192kbps => IsFr ? "192 kbps" : "192 kbps";
    public string SettingsPage_Content_256kbps => IsFr ? "256 kbps" : "256 kbps";
    public string SettingsPage_Content_320kbps => IsFr ? "320 kbps" : "320 kbps";
    public string SettingsPage_Content_Acryliceffetverredpo => IsFr ? "Acrylic (effet verre dépoli)" : "Acrylic (frosted glass effect)";
    public string SettingsPage_Content_Activ => IsFr ? "Activé" : "Enabled";
    public string SettingsPage_Content_Ajouterundossierdemu => IsFr ? "Ajouter un dossier de musique" : "Add a music folder";
    public string SettingsPage_Content_RescanFolders => IsFr ? "Scanner manuellement les dossiers" : "Manually scan folders";
    public string QualityCheck_Title => IsFr ? "Contrôle qualité de la bibliothèque" : "Library quality check";
    public string QualityCheck_Desc => IsFr
        ? "Détecte les sons sans cover, les fichiers corrompus ou introuvables, les doublons et les tags incohérents, avec des corrections rapides suggérées."
        : "Detects tracks without cover, corrupted or missing files, duplicates and inconsistent tags, with quick suggested fixes.";
    public string QualityCheck_Button => IsFr ? "Analyser la bibliothèque" : "Analyze library";
    public string SettingsPage_Header_WatchFolders => IsFr ? "Surveillance automatique des dossiers" : "Watch music folders automatically";
    public string SettingsPage_Text_WatchFoldersDesc => IsFr ? "Détecte automatiquement les ajouts, modifications et suppressions de fichiers musicaux sans devoir rescanner toute la bibliothèque." : "Automatically detects added, modified, or deleted music files without rescanning the entire library.";
    public string SettingsPage_Content_RemoveFolder => IsFr ? "Retirer" : "Remove";
    public string SettingsPage_Content_Albums => IsFr ? "Albums" : "Albums";
    public string SettingsPage_Content_Artistes => IsFr ? "Artistes" : "Artists";
    public string SettingsPage_Content_Bibliothque => IsFr ? "Bibliothèque" : "Library";
    public string SettingsPage_Content_Choisir => IsFr ? "Choisir" : "Choose";
    public string SettingsPage_Content_Couleurunie => IsFr ? "Couleur unie" : "Solid color";
    public string SettingsPage_Content_Halloween => IsFr ? "Halloween (thème spécial)" : "Halloween (special theme)";
    public string SettingsPage_Content_Christmas => IsFr ? "Noël (thème spécial)" : "Christmas (special theme)";
    public string SettingsPage_Text_CustomColor => IsFr ? "Couleur personnalisée" : "Custom color";
    public string SettingsPage_Header_CustomGradient => IsFr ? "Fond en dégradé" : "Gradient background";
    public string SettingsPage_Text_CustomGradientDesc => IsFr ? "Mélange 2 à 5 couleurs de ton choix en fond d'application. Elles sont légèrement assombries si besoin pour que le texte reste lisible. Disponible avec la couleur personnalisée." : "Blend 2 to 5 colors of your choice as the app background. They are slightly darkened if needed so the text stays readable. Available with the custom color.";
    public string SettingsPage_Text_AddGradientColor => IsFr ? "Ajouter une couleur" : "Add a color";
    public string SettingsPage_Content_RemoveGradientColor => IsFr ? "Supprimer cette couleur" : "Remove this color";
    public string SettingsPage_Header_Grain => IsFr ? "Grain d'arrière-plan" : "Background grain";
    public string SettingsPage_Header_GrainAnimated => IsFr ? "Grain anim\u00e9" : "Animated grain";
    public string SettingsPage_Text_GrainAnimatedDesc => IsFr ? "Le grain bouge en permanence, comme une pellicule, au lieu de rester fixe." : "The grain keeps shifting, like film, instead of staying still.";
    public string SettingsPage_Text_GrainDesc => IsFr ? "Ajoute une texture granuleuse sur le fond de l'application (couleur unie, personnalisée, Halloween, Noël)." : "Adds a grainy texture to the app background (solid color, custom, Halloween, Christmas).";

    // Noms des couleurs de la palette (infobulles). ThemePresets.All garde les noms francais comme identifiants ; on traduit a l'affichage.
    public string ThemePresetName(string name)
    {
        if (IsFr) return name;
        return name switch
        {
            "Violet Nuit" => "Night Violet",
            "Bleu Océan" => "Ocean Blue",
            "Émeraude" => "Emerald",
            "Corail" => "Coral",
            "Rose Magenta" => "Magenta Pink",
            "Ambre" => "Amber",
            "Gris Ardoise" => "Slate Gray",
            "Noir Absolu" => "Pure Black",
            "Blanc Pur" => "Pure White",
            _ => name
        };
    }
    public string SettingsPage_Text_GrainAmount => IsFr ? "Intensité du grain" : "Grain intensity";
    public string SettingsPage_Content_Dossiers => IsFr ? "Dossiers" : "Folders";
    public string SettingsPage_Content_Dsactiv => IsFr ? "Désactivé" : "Disabled";
    public string SettingsPage_Content_Englishen => IsFr ? "English (en)" : "English (en)";
    public string SettingsPage_Content_Exporterlabibliothqu => IsFr ? "Exporter toutes les playlists" : "Export all playlists";
    public string SettingsPage_Content_FLACsanspertegrosfic => IsFr ? "FLAC (sans perte)" : "FLAC (lossless)";
    public string SettingsPage_Content_Franaisfr => IsFr ? "Français (fr)" : "Français (fr)";
    public string SettingsPage_Content_Genres => IsFr ? "Genres" : "Genres";
    public string SettingsPage_Content_Importeruneplaylistm => IsFr ? "Importer une playlist (.m3u)" : "Import a playlist (.m3u)";
    public string SettingsPage_Content_M4AAAC => IsFr ? "M4A (AAC)" : "M4A (AAC)";
    public string SettingsPage_Content_MP3compatibleunivers => IsFr ? "MP3 (compatible universellement)" : "MP3 (universally compatible)";
    public string SettingsPage_Content_Meilleurequalitsourc => IsFr ? "Meilleure qualité source" : "Best source quality";
    public string SettingsPage_Content_MicaAltplussombre => IsFr ? "Mica Alt (plus sombre)" : "Mica Alt (darker)";
    public string SettingsPage_Content_Micarecommand => IsFr ? "Mica (recommandé)" : "Mica (recommended)";
    public string SettingsPage_Content_Opusrecommandmeilleu => IsFr ? "Opus (recommandé)" : "Opus (recommended)";
    public string SettingsPage_Content_Playlists => IsFr ? "Playlists" : "Playlists";
    public string SettingsPage_Content_Restaurerlesancienst => IsFr ? "Restaurer" : "Restore";
    public string SettingsPage_Content_Statistiquesdcoute => IsFr ? "Statistiques d'écoute" : "Listening statistics";
    public string SettingsPage_Content_Tlchargement => IsFr ? "Téléchargement" : "Download";
    public string SettingsPage_Content_VorbisOGG => IsFr ? "Vorbis (OGG)" : "Vorbis (OGG)";
    public string SettingsPage_Content_WAVnoncompress => IsFr ? "WAV (non compressé)" : "WAV (uncompressed)";
    public string SettingsPage_Header_Activerleboutondelas => IsFr ? "Activer le bouton" : "Enable button";
    public string SettingsPage_Header_Activerlgaliseur => IsFr ? "Activer l'égaliseur" : "Enable equalizer";
    public string SettingsPage_Header_Boutonderecherchedes => IsFr ? "Bouton de recherche des paroles" : "Lyrics search button";
    public string SettingsPage_Header_Dbordementdugradient => IsFr ? "Débordement du gradient" : "Gradient overflow";
    public string SettingsPage_Header_DmarreravecWindows => IsFr ? "Démarrer avec Windows" : "Start with Windows";
    public string SettingsPage_Header_Dmarrerdirectementen => IsFr ? "Démarrer réduit (zone de notification)" : "Start minimized (system tray)";
    public string SettingsPage_Header_Modeaudioexclusifqua => IsFr ? "Mode audio exclusif" : "Exclusive audio mode";
    public string SettingsPage_Header_Normalisationduvolum => IsFr ? "Normalisation du volume" : "Volume normalization";
    public string SettingsPage_Header_WeightedShuffle => IsFr ? "Lecture aléatoire pondérée" : "Weighted shuffle";
    public string SettingsPage_Header_AutoTagQuality => IsFr ? "Autotag : recherche de haute qualité" : "Autotag: high-quality search";
    public string SettingsPage_Header_ShowAllCovers => IsFr ? "Afficher toutes les covers" : "Show all covers";
    public string SettingsPage_Text_ShowAllCoversDesc => IsFr ? "Par défaut, les sons d'un même album partagent une seule cover : c'est le plus léger en mémoire et en espace disque. Activée, chaque son affiche sa vraie cover. L'analyse des nouveaux sons est aussi un peu plus longue, et l'activation ou la désactivation relit les covers de toute la bibliothèque, ce qui peut prendre un moment." : "By default, tracks from the same album share a single cover: this is the lightest option for memory and disk space. When on, each track shows its own real cover. Scanning new tracks is also slightly slower, and toggling this re-reads the covers of your whole library, which can take a moment.";
    public string SettingsPage_Text_AutoTagQualityDesc => IsFr ? "Activé : vérifie l'album d'origine et l'année de sortie via MusicBrainz pour des métadonnées plus justes, mais c'est plus lent. Désactivé : résultat nettement plus rapide, mais l'album ou l'année peuvent être moins précis (ex. une compilation au lieu de l'album studio)." : "On: checks the original album and release year via MusicBrainz for more accurate metadata, but it is slower. Off: much faster, but the album or year may be less accurate (e.g. a compilation instead of the studio album).";
    public string SettingsPage_Text_WeightedShuffleDesc => IsFr ? "Évite de rejouer trop souvent les mêmes morceaux dans la bibliothèque en favorisant les titres moins écoutés ou oubliés." : "Avoids replaying the same tracks too often in the library by favoring less played or forgotten songs.";
    public string SettingsPage_Header_Rduiredanslabarredes => IsFr ? "Réduire dans la barre des tâches" : "Minimize to taskbar";
    public string SettingsPage_Header_Rechercheautomatique => IsFr ? "Recherche automatique de pochettes" : "Automatic cover search";
    public string SettingsPage_Text_RechercheautomatiqueDesc => IsFr ? "Télécharge automatiquement les pochettes manquantes depuis Internet." : "Automatically downloads missing cover art from the internet.";
    public string SettingsPage_Header_Traductiondesparoles => IsFr ? "Traduction des paroles" : "Lyrics translation";
    public string SettingsPage_Text_Ajusteautomatiquemen => IsFr ? "Ajuste automatiquement le volume pour que tous les morceaux soient au même niveau sonore." : "Automatically adjusts the volume so all tracks are at the same audio level.";
    public string SettingsPage_Text_AjustelegaindBdechaq => IsFr ? "Ajuste le gain (dB) de chaque bande de fréquence pour modifier le rendu sonore." : "Adjusts the gain (dB) of each frequency band to change the sound output.";
    public string SettingsPage_Text_Apparence => IsFr ? "Apparence" : "Appearance";
    public string SettingsPage_Text_AssistantPrompt => IsFr ? "Assistant Prompt" : "Prompt Assistant";
    public string SettingsPage_RestoreAITags => IsFr ? "Restaurer les tags originaux" : "Restore original tags";
    public string SettingsPage_RestoreAITagsDesc => IsFr ? "Annule les modifications de l'assistant et relit les tags depuis les fichiers." : "Reverts AI modifications and re-reads tags from files.";
    public string SettingsPage_RestoreAITagsBtn => IsFr ? "Restaurer" : "Restore";
    public string QueuePage_Btn_ClearAll => IsFr ? "Tout effacer" : "Clear all";
    public string SettingsPage_Text_Bibliothquemusicale => IsFr ? "Bibliothèque musicale" : "Music Library";
    public string SettingsPage_Text_Catgoriesaffichesdan => IsFr ? "Catégories affichées" : "Displayed categories";
    public string SettingsPage_Text_Codecoptionnel => IsFr ? "Codec (optionnel)" : "Codec (optional)";
    public string SettingsPage_Text_Couleurduthme => IsFr ? "Couleur du thème" : "Theme color";
    public string SettingsPage_Text_DonneResonauna => IsFr ? "Donne à Resona un accès exclusif au périphérique audio (contourne le mixeur de volume de Windows, ce qui peut bloquer le son des autres applications)." : "Gives Resona exclusive access to the audio device (bypasses Windows volume mixer, which may prevent other apps from playing sound).";
    public string SettingsPage_Text_Dossierdedestination => IsFr ? "Dossier de destination" : "Destination folder";
    public string SettingsPage_Text_Dossierdetlchargemen => IsFr ? "Dossier de téléchargement" : "Download folder";
    public string SettingsPage_Text_Exempleslibopuslibmp => IsFr ? "Exemples : libopus, libmp3lame, aac, copy. Laisse vide pour le choix par défaut du format." : "Examples: libopus, libmp3lame, aac, copy. Leave empty for default format choice.";
    public string SettingsPage_Text_Fonctionnalits => IsFr ? "Fonctionnalités" : "Features";
    public string SettingsPage_Text_Formatdufichier => IsFr ? "Format du fichier" : "File format";
    public string SettingsPage_Text_Laissvidecodecnatifd => IsFr ? "Laisse vide (codec natif du site) ou force un encodage :" : "Leave empty (native codec) or force encoding:";
    public string SettingsPage_Text_Lapplicationserduitd => IsFr ? "L'application se réduit dans la zone de notification au lieu de se fermer." : "The application minimizes to the notification area instead of closing.";
    public string SettingsPage_Text_Legradientdbordeaude => IsFr ? "Le gradient déborde au-dessus du lecteur pour un effet visuel plus immersif." : "The gradient overflows above the player for a more immersive visual effect.";
    public string SettingsPage_Header_GradientDansLeLecteur => IsFr ? "Gradient du lecteur" : "Player gradient";
    public string SettingsPage_Text_GradientDansLeLecteurDesc => IsFr ? "Affiche un gradient de la couleur de la pochette dans le lecteur. Désactivé, le débordement du gradient est aussi désactivé." : "Shows a gradient based on the cover color inside the player. When disabled, the gradient overflow is disabled too.";
    public string SettingsPage_Header_AudioReactiveTheme => IsFr ? "Thème réactif au son" : "Audio-reactive theme";
    public string SettingsPage_Text_AudioReactiveThemeDesc => IsFr ? "Fait réagir dynamiquement les couleurs et nuances du thème sélectionné au rythme de la musique." : "Dynamically modulates the selected theme's colors and shades to the rhythm of the music.";
    public string SettingsPage_Header_NowPlayingEqualizer => IsFr ? "Animation égaliseur sur la grosse cover" : "Equalizer animation on the large cover";
    public string SettingsPage_Text_NowPlayingEqualizerDesc => IsFr ? "Affiche une animation d'égaliseur (barres animées au rythme de la musique) en bas de la grosse cover centrale du lecteur." : "Shows an equalizer animation (bars moving to the rhythm of the music) at the bottom of the large central cover in the player view.";
    public string SettingsPage_Text_Meilleurequalitsourc => IsFr ? "Meilleure qualité source" : "Best source quality";
    public string SettingsPage_Text_NcessiteRduireenbarr => IsFr ? "Nécessite d'activer les options 'Réduire dans la barre des tâches' et 'Démarrer avec Windows'." : "Requires enabling the 'Minimize to taskbar' and 'Start with Windows' options.";
    public string SettingsPage_Text_Playlists => IsFr ? "Playlists" : "Playlists";
    public string SettingsPage_Text_SiActivunboutonParol => IsFr ? "Si Activé, un bouton \"Paroles\" apparaît." : "If Enabled, a \"Lyrics\" button appears.";
    public string SettingsPage_Text_Styledefonddefentre => IsFr ? "Style de fond de fenêtre" : "Window background style";
    public string SettingsPage_Text_Systme => IsFr ? "Système" : "System";
    public string SettingsPage_Text_Tlchargement => IsFr ? "Téléchargement" : "Download";
    public string SettingsPage_Text_Traduitautomatiqueme => IsFr ? "Nécessite d'activer le bouton Paroles." : "Requires the Lyrics button to be enabled.";
    public string SettingsPage_Text_galiseur => IsFr ? "Égaliseur" : "Equalizer";
    public string SettingsPage_Text_qualitdbitcible => IsFr ? "Qualité / Débit cible" : "Quality / Target bitrate";
    public string StatisticsPage_Text_Statistiques => IsFr ? "Statistiques" : "Statistics";

    public string SettingsPage_Text_Updates => IsFr ? "Mises à jour" : "Updates";
    public string SettingsPage_Text_AutoUpdate => IsFr ? "Vérifier les mises à jour au lancement" : "Check for updates on startup";
    public string SettingsPage_Text_ClearCovers => IsFr ? "Vider le cache des pochettes automatiques" : "Clear automatic cover cache";
    public string SettingsPage_Text_CheckUpdate => IsFr ? "Rechercher une mise à jour" : "Check for updates";
    public string SettingsPage_Text_Logs => IsFr ? "Journal des erreurs" : "Error log";
    public string SettingsPage_Text_LogsDesc => IsFr ? "Consulter les erreurs enregistrées par Resona (utile pour signaler un problème)." : "View the errors recorded by Resona (useful when reporting a problem).";
    public string SettingsPage_Text_ViewLogs => IsFr ? "Voir le journal" : "View log";
    public string Log_Empty => IsFr ? "Aucune erreur enregistrée." : "No errors recorded.";
    public string Log_Copy => IsFr ? "Copier" : "Copy";
    public string Log_OpenFolder => IsFr ? "Ouvrir le dossier" : "Open folder";
    public string Log_Clear => IsFr ? "Vider le journal" : "Clear log";
    public string Log_Close => IsFr ? "Fermer" : "Close";
    public string Update_NewVersion_Title => IsFr ? "Nouvelle mise à jour" : "New update available";
    public string Update_NewVersion_Message => IsFr ? "Une nouvelle version de Resona est disponible. Voulez-vous la télécharger ?" : "A new version of Resona is available. Do you want to download it?";
    public string Update_Download => IsFr ? "Télécharger" : "Download";
    public string Update_Close => IsFr ? "Fermer" : "Close";

    // Nouveautes (patch note de la version, pris sur la release GitHub)
    public string SettingsPage_Text_WhatsNew => IsFr ? "Voir les nouveaut\u00e9s" : "See what's new";
    public string WhatsNew_Title => IsFr ? "Nouveaut\u00e9s" : "What's new";
    public string WhatsNew_Close => IsFr ? "Fermer" : "Close";
    public string WhatsNew_ViewOnGitHub => IsFr ? "Voir sur GitHub" : "View on GitHub";

    // ---- Sauvegarde (import / export des reglages et de la bibliotheque) ----
    public string SettingsPage_Text_Backup => IsFr ? "Sauvegarde" : "Backup";
    public string Backup_Desc => IsFr
        ? "Exporte ou importe tes r\u00e9glages et les donn\u00e9es de ta biblioth\u00e8que (playlists, statistiques...) pour les sauvegarder ou les transf\u00e9rer sur un autre PC."
        : "Export or import your settings and library data (playlists, statistics...) to back them up or move them to another PC.";
    public string Backup_ExportBtn => IsFr ? "Exporter..." : "Export...";
    public string Backup_ImportBtn => IsFr ? "Importer..." : "Import...";
    public string Backup_ExportTitle => IsFr ? "Exporter une sauvegarde" : "Export a backup";
    public string Backup_ImportTitle => IsFr ? "Importer une sauvegarde" : "Import a backup";
    public string Backup_ChooseExport => IsFr ? "Choisis ce que tu veux exporter :" : "Choose what to export:";
    public string Backup_ChooseImport => IsFr ? "Choisis ce que tu veux importer :" : "Choose what to import:";
    public string Backup_Export => IsFr ? "Exporter" : "Export";
    public string Backup_Import => IsFr ? "Importer" : "Import";
    public string Backup_Cancel => IsFr ? "Annuler" : "Cancel";
    public string Backup_Close => IsFr ? "Fermer" : "Close";
    public string Backup_FileType => IsFr ? "Sauvegarde Resona" : "Resona backup";

    public string Backup_Cat_Settings => IsFr ? "R\u00e9glages de l'application" : "App settings";
    public string Backup_Cat_SettingsDesc => IsFr
        ? "Th\u00e8me, audio, \u00e9galiseur, affichage, syst\u00e8me... (sans les dossiers ni les chemins propres \u00e0 ce PC)"
        : "Theme, audio, equalizer, display, system... (without folders or paths specific to this PC)";
    public string Backup_Cat_Folders => IsFr ? "Dossiers de la biblioth\u00e8que" : "Library folders";
    public string Backup_Cat_FoldersDesc => IsFr
        ? "Dossiers de musique, dossier de t\u00e9l\u00e9chargement et fichiers retir\u00e9s de l'app"
        : "Music folders, download folder and files removed from the app";
    public string Backup_Cat_Playlists => IsFr ? "Playlists et Favoris" : "Playlists and Favorites";
    public string Backup_Cat_PlaylistsDesc => IsFr ? "Avec leurs pochettes personnalis\u00e9es" : "Including their custom covers";
    public string Backup_Cat_Statistics => IsFr ? "Statistiques d'\u00e9coute" : "Listening statistics";
    public string Backup_Cat_StatisticsDesc => IsFr ? "Nombre d'\u00e9coutes par titre et temps d'\u00e9coute total" : "Play counts per track and total listening time";
    public string Backup_Cat_Ai => IsFr ? "Donn\u00e9es d'affichage (IA incluse)" : "Display data (AI included)";
    public string Backup_Cat_AiDesc => IsFr
        ? "Tout ce que tu as modifi\u00e9 uniquement dans l'app, sans toucher aux fichiers audio : titre, artiste, album, genre, ann\u00e9e, n\u00b0 de piste et pochette de chaque son (choisie ou r\u00e9cup\u00e9r\u00e9e automatiquement), renommages d'artistes / albums / genres (dont ceux du nettoyage IA). L'export lit les tags de tous les fichiers : il peut prendre un moment et alourdir le fichier."
        : "Everything you changed only inside the app, without touching the audio files: each track's title, artist, album, genre, year, track number and cover (picked or fetched automatically), artist / album / genre renames (including those from the AI cleanup). Exporting reads the tags of every file, so it can take a moment and make the file larger.";
    public string Backup_Cat_Lyrics => IsFr ? "Paroles en cache" : "Cached lyrics";
    public string Backup_Cat_LyricsDesc => IsFr ? "Peut alourdir nettement le fichier" : "Can make the file significantly larger";
    public string Backup_Cat_LyricsEdits => IsFr ? "Paroles personnalis\u00e9es" : "Custom lyrics";
    public string Backup_Cat_LyricsEditsDesc => IsFr ? "Paroles que tu as choisies ou modifi\u00e9es \u00e0 la main (impossibles \u00e0 re-t\u00e9l\u00e9charger)" : "Lyrics you picked or edited by hand (cannot be downloaded again)";

    public string Backup_NothingSelected => IsFr ? "S\u00e9lectionne au moins une cat\u00e9gorie." : "Select at least one category.";
    public string Backup_ImportNote => IsFr
        ? "Les r\u00e9glages sont remplac\u00e9s ; les dossiers, playlists et statistiques sont fusionn\u00e9s avec l'existant. Une sauvegarde automatique de l'\u00e9tat actuel est cr\u00e9\u00e9e avant l'import."
        : "Settings are replaced; folders, playlists and statistics are merged with what you already have. An automatic backup of the current state is created before importing.";
    public string Backup_ImportFrom => IsFr ? "Sauvegarde du {0} (Resona {1})" : "Backup from {0} (Resona {1})";
    public string Backup_Exporting => IsFr ? "Export en cours..." : "Exporting...";
    public string Backup_Importing => IsFr ? "Import en cours..." : "Importing...";
    public string Backup_ExportDone => IsFr ? "Sauvegarde export\u00e9e :" : "Backup exported:";
    public string Backup_ExportError => IsFr ? "L'export a \u00e9chou\u00e9 :" : "Export failed:";
    public string Backup_ImportError => IsFr ? "L'import a \u00e9chou\u00e9 :" : "Import failed:";
    public string Backup_ImportInvalid => IsFr ? "Ce fichier n'est pas une sauvegarde Resona valide." : "This file is not a valid Resona backup.";
    public string Backup_ImportDoneTitle => IsFr ? "Import termin\u00e9" : "Import complete";
    public string Backup_ReportSettings => IsFr ? "R\u00e9glages : appliqu\u00e9s" : "Settings: applied";
    public string Backup_ReportFolders => IsFr ? "Dossiers : {0} ajout\u00e9(s), {1} introuvable(s) sur ce PC (ignor\u00e9s)" : "Folders: {0} added, {1} not found on this PC (skipped)";
    public string Backup_ReportPlaylists => IsFr ? "Playlists : {0} import\u00e9e(s), {1} titre(s) ajout\u00e9(s), {2} titre(s) introuvable(s) dans ta biblioth\u00e8que" : "Playlists: {0} imported, {1} track(s) added, {2} track(s) not found in your library";
    public string Backup_ReportStats => IsFr ? "Statistiques : {0} titre(s) mis \u00e0 jour" : "Statistics: {0} track(s) updated";
    public string Backup_ReportAi => IsFr ? "Donn\u00e9es d'affichage : {0} correspondance(s) fusionn\u00e9e(s)" : "Display data: {0} mapping(s) merged";
    public string Backup_ReportDisplayEdits => IsFr ? "Modifs d'affichage des sons : {0} appliqu\u00e9e(s), {1} son(s) introuvable(s) dans ta biblioth\u00e8que" : "Track display edits: {0} applied, {1} track(s) not found in your library";
    public string Backup_ReportLyricsEdits => IsFr ? "Paroles personnalis\u00e9es : {0} ajout\u00e9e(s), {1} d\u00e9j\u00e0 pr\u00e9sente(s) sur ce PC (conserv\u00e9es), {2} titre(s) introuvable(s)" : "Custom lyrics: {0} added, {1} already on this PC (kept), {2} track(s) not found";
    public string Backup_ReportLyrics => IsFr ? "Paroles : {0} titre(s) compl\u00e9t\u00e9(s)" : "Lyrics: {0} track(s) filled in";
    public string Backup_ReportSafety => IsFr ? "Ancien \u00e9tat sauvegard\u00e9 dans :" : "Previous state saved to:";
    public string Backup_RestartPrompt => IsFr ? "Resona doit red\u00e9marrer pour appliquer l'import." : "Resona needs to restart to apply the import.";
    public string Backup_RestartNow => IsFr ? "Red\u00e9marrer maintenant" : "Restart now";
    public string Backup_Later => IsFr ? "Plus tard" : "Later";

    // ---- Mise a jour automatique de yt-dlp ----
    public string YtDlp_AutoUpdate => IsFr ? "Mettre \u00e0 jour yt-dlp automatiquement" : "Update yt-dlp automatically";
    public string YtDlp_AutoUpdateDesc => IsFr
        ? "V\u00e9rifie au plus une fois par jour, en arri\u00e8re-plan. Garde les t\u00e9l\u00e9chargements fonctionnels quand YouTube change."
        : "Checks at most once a day, in the background. Keeps downloads working when YouTube changes.";
    public string YtDlp_UpdateNow => IsFr ? "Mettre \u00e0 jour yt-dlp maintenant" : "Update yt-dlp now";
    public string YtDlp_Version => IsFr ? "Version de yt-dlp : {0}" : "yt-dlp version: {0}";
    public string YtDlp_NotInstalled => IsFr ? "pas encore install\u00e9 (t\u00e9l\u00e9charg\u00e9 au premier t\u00e9l\u00e9chargement)" : "not installed yet (downloaded with your first download)";
    public string YtDlp_Updating => IsFr ? "Mise \u00e0 jour..." : "Updating...";
    public string YtDlp_UpToDate => IsFr ? "yt-dlp est d\u00e9j\u00e0 \u00e0 jour." : "yt-dlp is already up to date.";
    public string YtDlp_Updated => IsFr ? "yt-dlp mis \u00e0 jour : {0}" : "yt-dlp updated: {0}";
    public string YtDlp_Failed => IsFr ? "La mise \u00e0 jour de yt-dlp a \u00e9chou\u00e9 (v\u00e9rifie ta connexion, ou que le dossier de l'app est modifiable)." : "Could not update yt-dlp (check your connection, or that the app folder is writable).";
    public string YtDlp_Busy => IsFr ? "Un t\u00e9l\u00e9chargement est en cours, r\u00e9essaie dans un instant." : "A download is in progress, try again in a moment.";
    public string WhatsNew_NoNotes => IsFr ? "Cette version n'a pas de notes de mise \u00e0 jour." : "This version has no release notes.";
    public string WhatsNew_NotFound => IsFr ? "Impossible de trouver les notes de cette version sur GitHub." : "Could not find the release notes for this version on GitHub.";
    public string WhatsNew_Error => IsFr ? "Impossible de r\u00e9cup\u00e9rer les nouveaut\u00e9s. V\u00e9rifiez votre connexion Internet." : "Could not load the release notes. Check your internet connection.";
    public string Update_UpToDate_Title => IsFr ? "Vous êtes à jour" : "You are up to date";
    public string Update_UpToDate_Message => IsFr ? "Vous possédez déjà la dernière version de Resona." : "You already have the latest version of Resona.";


    public string AlbumsPage_Sort_Artist => IsFr ? "Artiste (A-Z)" : "Artist (A-Z)";
    public string AlbumsPage_Sort_Recent => IsFr ? "Ajout récent" : "Recently added";


    public string FormatAlbumDuration(TimeSpan t)
    {
        if (t.TotalHours >= 1)
            return IsFr ? $"{(int)t.TotalHours} h {t.Minutes} min {t.Seconds} s" : $"{(int)t.TotalHours} h {t.Minutes} m {t.Seconds} s";
        else
            return IsFr ? $"{t.Minutes} min {t.Seconds} s" : $"{t.Minutes} m {t.Seconds} s";
    }


    public string SettingsPage_Header_SaveWindowPosition => IsFr ? "Mémoriser la position de la fenêtre" : "Remember window position";
    public string SettingsPage_Header_SaveWindowSize => IsFr ? "Mémoriser la taille de la fenêtre" : "Remember window size";


    public string LibraryPage_Sort_Title => IsFr ? "Titre" : "Title";
    public string LibraryPage_Sort_Artist => IsFr ? "Artiste" : "Artist";
    public string LibraryPage_Sort_Album => IsFr ? "Album" : "Album";
    public string LibraryPage_Sort_Duration => IsFr ? "Durée" : "Duration";
    public string LibraryPage_Sort_DateAdded => IsFr ? "Date d'ajout" : "Date added";
    public string PlaylistsPage_Sort_Name => IsFr ? "Nom" : "Name";
    public string PlaylistsPage_Sort_Count => IsFr ? "Nombre de sons" : "Track count";


	public string SettingsPage_UpNextPanel => IsFr ? "Afficher le panneau À venir " : "Show Up Next panel";
	public string MainWindow_UpNext_Header => IsFr ? "À venir" : "Up next";
	public string MainWindow_UpNext_Playing => IsFr ? "En cours de lecture" : "Currently playing";
	public string MainWindow_UpNext_FromAlbum => IsFr ? "Depuis l'album :" : "From album:";
	public string MainWindow_UpNext_FromPlaylist => IsFr ? "Depuis la playlist :" : "From playlist:";
	public string MainWindow_UpNext_FromArtist => IsFr ? "Depuis l'artiste :" : "From artist:";
	public string MainWindow_UpNext_FromLibrary => IsFr ? "Depuis la bibliothèque" : "From library";
	public string MainWindow_UpNext_ManualQueue => IsFr ? "File d'attente manuelle" : "Manual queue";

    public string SettingsPage_Text_TraitementAudio => IsFr ? "Traitement Audio" : "Audio Processing";
    public string SettingsPage_Header_EnableCrossfade => IsFr ? "Activer le fondu enchaîné" : "Enable crossfade";
    public string SettingsPage_Header_CrossfadeDuration => IsFr ? "Durée du fondu (millisecondes)" : "Crossfade duration (milliseconds)";
    public string Discord_Idle => IsFr ? "Inactif" : "Idle";
    public string Discord_Browsing => IsFr ? "Parcours la bibliothèque" : "Browsing library";
    public string SettingsPage_Header_EnableDiscord => IsFr ? "Activer Discord Rich Presence" : "Enable Discord Rich Presence";
    public string SettingsPage_Header_ShowMiniPlayer => IsFr ? "Activer le bouton Mini Lecteur" : "Enable Mini Player button";

    public string SettingsPage_Text_PlayerButtons => IsFr ? "Boutons du lecteur" : "Player buttons";
    public string SettingsPage_Header_MiniPlayerAlwaysOnTop => IsFr ? "Toujours au premier plan" : "Always on top";
    public string SettingsPage_Header_UpNextButton => IsFr ? "À venir" : "Up Next";
    public string SettingsPage_Header_LyricsButton => IsFr ? "Paroles" : "Lyrics";
    public string SettingsPage_Header_MiniPlayerButton => IsFr ? "Mini lecteur" : "Mini player";
    public string SettingsPage_Header_AIAssistantButton => IsFr ? "Assistant IA" : "AI assistant";


    public string SettingsPage_Text_MiniPlayerAlwaysOnTopDesc => IsFr ? "Nécessite d'activer le bouton Mini lecteur." : "Requires the Mini player button to be enabled.";
    public string SettingsPage_Text_DiscordDesc => IsFr
        ? "Affiche la musique que vous écoutez sur votre profil Discord. La pochette est d'abord recherchée en ligne ; si elle n'est pas trouvée, elle est envoyée (redimensionnée, jamais le fichier audio) sur un hébergeur d'images temporaire pour que Discord puisse l'afficher. À défaut, le logo Resona est affiché."
        : "Displays the music you are listening to on your Discord profile. The cover is first looked up online; if it can't be found, it is uploaded (resized, never the audio file) to a temporary image host so Discord can display it. Otherwise, the Resona logo is shown.";

}