using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Resona.Models;

namespace Resona;

/// <summary>
/// Transitions douces au changement de son (toutes les vues : barre du lecteur normale, grosse cover, mini lecteur) :
///  - textes / pochette : fondu enchaine (sortie rapide de l'ancien contenu, puis entree douce du nouveau) au lieu d'un changement sec ;
///  - couleur du degrade de la barre du lecteur : fondu d'une couleur a l'autre au lieu d'un saut ;
///  - barre de lecture : elle s'etire / se retracte en douceur quand les nouveaux textes changent sa largeur.
/// Tout est cosmetique : en cas de probleme, on applique le nouveau contenu directement.
/// </summary>
public sealed partial class MainWindow
{
    private const int TrackFadeOutMs = 120;
    private const int TrackFadeInMs = 280;
    private const double TrackFadeSlidePx = 6.0;
    private const int TrackColorTweenMs = 500;
    private const double CoverOverlayPrimeOpacity = 0.02;   // calque de transition presque invisible : sa texture est creee avant le fondu
    private const double CoverOverlayEndOpacity = 0.999;    // jamais 1,0 : pas de changement de mode de rendu en fin de fondu
    private const int TrackFadeReadyTimeoutMs = 900;   // attente maximale du chargement d'une image avant de la montrer

    // Idle = rien en cours ; Out = l'ancien contenu disparait ; Wait = nouveau contenu pose mais element encore invisible, le temps que
    // son image soit chargee ; In = le nouveau contenu apparait.
    private enum FadePhase { Idle, Out, Wait, In }

    private sealed class FadeState
    {
        public Storyboard? Sb;
        public FadePhase Phase;
        public long PhaseStart;
        public Action? PendingApply;
        public string? PendingKey;
        public Func<Task>? PendingReady;
        public int PendingInDelayMs;
        public bool PendingSlide;
        public int InDelayMs;
        public int WaitToken;
        public string? ShownKey;
        public double BaseOpacity = 1.0;
        public Storyboard? Prime;   // maintient l'element quasi invisible (pas a 0) quelques images, le temps que sa texture soit creee
    }

    private readonly Dictionary<UIElement, FadeState> _fadeStates = new();
    private bool _fadeApplying;   // vrai pendant l'application du nouveau contenu : evite qu'un appel imbrique relance un fondu
    private long _playerCoverNoFadeUntil;   // apparition de la barre du lecteur : la cover est posee directement, sans fondu a elle

    // Textes du lecteur (barre normale et grosse cover). Les trois textes changent EN MEME TEMPS (la mise en page ne change qu'une
    // fois, donc la barre de lecture ne bouge qu'une fois, et pas du tout si la place prise est la meme) ; seule l'apparition est
    // decalee en cascade : titre, puis artiste, puis album.
    private void SetNowPlayingTextAnimated(Track track)
    {
        _barAdaptUntil = Environment.TickCount64 + 900;   // la barre de lecture peut changer de taille avec les nouveaux textes : adaptation animee
        FadeText(NowPlayingTitle, track.Title, 0);
        FadeText(NowPlayingArtist, track.Artist, 45);
        FadeText(NowPlayingAlbum, track.Album, 90);
    }

    private void FadeText(ContentControl control, string? text, int inDelayMs)
    {
        FadeSwap(control, text, () => control.Content = text, inDelayMs, slide: true, current: () => control.Content as string);
    }

    /// <summary>
    /// Remplace le contenu d'un element par un fondu enchaine. `key` identifie le nouveau contenu (texte, chemin de pochette...) :
    /// s'il est deja affiche, rien ne bouge. Un changement qui arrive pendant la sortie de l'ancien contenu : le plus recent gagne.
    /// `inDelayMs` retarde seulement l'apparition (cascade). `ready` (optionnel) : tache terminee quand le nouveau contenu est pret a
    /// etre vu (image chargee) : l'element reste invisible jusque-la, pour ne jamais montrer une image pas encore decodee.
    /// </summary>
    private void FadeSwap(UIElement el, string? key, Action apply, int inDelayMs = 0, bool slide = true, Func<string?>? current = null, Func<Task>? ready = null)
    {
        string newKey = key ?? string.Empty;
        try
        {
            if (!_fadeStates.TryGetValue(el, out FadeState? st))
            {
                st = new FadeState { BaseOpacity = el.Opacity };
                _fadeStates[el] = st;
            }

            // Securite : un fondu bloque (element decharge pendant l'animation...) ne doit jamais laisser le contenu invisible.
            if (st.Phase != FadePhase.Idle && Environment.TickCount64 - st.PhaseStart > 3000) ResetFade(st);

            string? shown = st.Phase == FadePhase.Out ? st.PendingKey
                          : st.Phase == FadePhase.Wait ? st.ShownKey
                          : (current != null ? current() : st.ShownKey);
            if (shown != null && newKey == shown) return;   // contenu inchange : pas d'animation

            bool canAnimate = el is FrameworkElement fe && fe.IsLoaded && fe.Visibility == Visibility.Visible
                              && fe.ActualWidth > 0 && fe.ActualHeight > 0
                              // grosse cover (cover du lecteur repliee) ou apparition de la barre : on ne l'anime pas
                              && !(ReferenceEquals(el, NowPlayingCoverBorder) && (_isNowPlayingModeActive || Environment.TickCount64 < _playerCoverNoFadeUntil));
            if (!canAnimate)
            {
                ResetFade(st);
                st.ShownKey = newKey;
                RunApply(apply);
                return;
            }

            // Une sortie est deja en cours : elle appliquera le contenu le plus recent.
            if (st.Phase == FadePhase.Out)
            {
                st.PendingApply = apply;
                st.PendingKey = newKey;
                st.PendingReady = ready;
                st.PendingInDelayMs = inDelayMs;
                st.PendingSlide = slide;
                return;
            }

            // Element deja invisible (attente d'une image) : on pose directement le contenu le plus recent et on attend a nouveau.
            if (st.Phase == FadePhase.Wait && st.Sb != null)
            {
                st.ShownKey = newKey;
                RunApply(apply);
                BeginWaitOrFadeIn(el, st, st.Sb, ready, inDelayMs, slide);
                return;
            }

            bool hadContent = st.Phase == FadePhase.In || !string.IsNullOrEmpty(current != null ? current() : st.ShownKey);
            if (!hadContent)
            {
                // Rien d'affiche avant : pas de sortie, seulement l'entree douce.
                ResetFade(st);
                st.ShownKey = newKey;
                RunApply(apply);
                StartFadeIn(el, st, inDelayMs, slide);
                return;
            }

            // Si on interrompt une entree, on repart de l'opacite estimee (les animations d'opacite tournent sur le compositeur :
            // la valeur lue cote interface ne bouge pas pendant l'animation).
            double from = st.Phase == FadePhase.In ? EstimateFadeInOpacity(st) : st.BaseOpacity;
            st.Sb?.Stop();

            var fadeOut = new DoubleAnimation
            {
                From = from,
                To = 0.0,
                Duration = TimeSpan.FromMilliseconds(TrackFadeOutMs),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
            };
            Storyboard.SetTarget(fadeOut, el);
            Storyboard.SetTargetProperty(fadeOut, "Opacity");
            var sb = new Storyboard();
            sb.Children.Add(fadeOut);

            st.Phase = FadePhase.Out;
            st.PhaseStart = Environment.TickCount64;
            st.PendingApply = apply;
            st.PendingKey = newKey;
            st.PendingReady = ready;
            st.PendingInDelayMs = inDelayMs;
            st.PendingSlide = slide;
            st.Sb = sb;

            sb.Completed += (_, _) =>
            {
                if (!ReferenceEquals(st.Sb, sb)) return;   // remplace entre-temps
                st.ShownKey = st.PendingKey;
                Action? pending = st.PendingApply;
                Func<Task>? pendingReady = st.PendingReady;
                int pendingDelay = st.PendingInDelayMs;
                bool pendingSlide = st.PendingSlide;
                st.PendingApply = null;
                st.PendingKey = null;
                st.PendingReady = null;
                RunApply(pending);
                BeginWaitOrFadeIn(el, st, sb, pendingReady, pendingDelay, pendingSlide);
            };
            sb.Begin();
        }
        catch
        {
            // Cosmetique : on applique directement le nouveau contenu.
            try { _fadeStates.Remove(el); } catch { }
            RunApply(apply);
        }
    }

    // Le nouveau contenu vient d'etre pose (element invisible, tenu a 0 par `heldOut`). S'il a une image a charger, on attend qu'elle
    // soit prete (avec un delai maximal) avant de lancer l'apparition : sinon l'image se decode en pleine apparition, et se voit
    // surgir d'un coup (flash) la premiere fois qu'une cover est affichee.
    private void BeginWaitOrFadeIn(UIElement el, FadeState st, Storyboard heldOut, Func<Task>? ready, int inDelayMs, bool slide)
    {
        if (ready == null)
        {
            StartFadeIn(el, st, inDelayMs, slide);   // l'entree demarre AVANT l'arret de la sortie : jamais d'image ou le contenu reapparait a plein
            heldOut.Stop();
            return;
        }

        st.Phase = FadePhase.Wait;
        st.PhaseStart = Environment.TickCount64;
        st.Sb = heldOut;
        int token = ++st.WaitToken;
        _ = WaitThenFadeInAsync(el, st, heldOut, ready, inDelayMs, slide, token);
    }

    private async Task WaitThenFadeInAsync(UIElement el, FadeState st, Storyboard heldOut, Func<Task> ready, int inDelayMs, bool slide, int token)
    {
        try
        {
            Task readyTask = ready();
            await Task.WhenAny(readyTask, Task.Delay(TrackFadeReadyTimeoutMs));
        }
        catch
        {
            // On montre quand meme le contenu
        }

        // Un element a opacite 0 n'est pas dessine : la texture de la nouvelle cover n'est alors creee qu'a la toute premiere image visible,
        // et ce travail (premiere fois qu'une cover est vue) se voit : flick noir. On la fait donc dessiner, a ~2 %, quelques images AVANT
        // le fondu (invisible a l'oeil), pour que le fondu ne demarre que sur une texture deja prete.
        if (st.WaitToken == token && st.Phase == FadePhase.Wait)
        {
            try
            {
                var primeAnim = new DoubleAnimation { To = 0.02, Duration = TimeSpan.FromMilliseconds(1) };
                Storyboard.SetTarget(primeAnim, el);
                Storyboard.SetTargetProperty(primeAnim, "Opacity");
                var prime = new Storyboard();
                prime.Children.Add(primeAnim);
                st.Prime = prime;
                prime.Begin();
                await Task.WhenAny(WaitFramesAsync(3), Task.Delay(150));
            }
            catch { }
        }

        if (st.WaitToken != token || st.Phase != FadePhase.Wait) return;   // remplace entre-temps
        try
        {
            StartFadeIn(el, st, inDelayMs, slide);
            heldOut.Stop();
        }
        catch { }
    }

    // Apparition : l'element reste a 0 pendant `delayMs` (cascade), puis monte a son opacite normale ; le nouveau contenu remonte aussi
    // legerement. Des images cles (et non une simple animation avec delai) : avant le delai, une animation "From" laisserait l'element
    // a sa valeur normale, donc visible.
    private void StartFadeIn(UIElement el, FadeState st, int delayMs, bool slide)
    {
        var sb = new Storyboard();
        try { st.Prime?.Stop(); } catch { }   // la montee demarre juste apres, dans le meme appel : aucune image intermediaire
        st.Prime = null;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var delay = TimeSpan.FromMilliseconds(delayMs);
        var end = TimeSpan.FromMilliseconds(delayMs + TrackFadeInMs);

        var fadeIn = new DoubleAnimationUsingKeyFrames();
        fadeIn.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = 0.0 });
        if (delayMs > 0) fadeIn.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = delay, Value = 0.0 });
        // Pour la cover (Border / Image), le fondu s'arrete a 0,999 et non a 1,0 : quand une animation d'opacite atteint exactement 1,0, le
        // compositeur repasse l'element en dessin direct (sans couche), et la premiere fois qu'une cover est vue sa texture n'est pas encore
        // prete dans ce mode : une image noire s'affiche a la toute fin du fondu. A 0,999 (invisible) l'element reste dans le meme mode
        // de rendu avant, pendant et apres la fin du fondu (l'animation n'est jamais arretee, voir plus bas).
        double fadeInEnd = (el is Border || el is Image) ? Math.Min(st.BaseOpacity, 0.999) : st.BaseOpacity;
        fadeIn.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = end, Value = fadeInEnd, EasingFunction = ease });
        Storyboard.SetTarget(fadeIn, el);
        Storyboard.SetTargetProperty(fadeIn, "Opacity");
        sb.Children.Add(fadeIn);

        if (slide && GetSlideTransform(el) is TranslateTransform t)
        {
            // Le nouveau contenu monte legerement en arrivant.
            var rise = new DoubleAnimationUsingKeyFrames();
            rise.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = TrackFadeSlidePx });
            if (delayMs > 0) rise.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = delay, Value = TrackFadeSlidePx });
            rise.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = end, Value = 0.0, EasingFunction = ease });
            Storyboard.SetTarget(rise, t);
            Storyboard.SetTargetProperty(rise, "Y");
            sb.Children.Add(rise);
        }

        st.Phase = FadePhase.In;
        st.PhaseStart = Environment.TickCount64;
        st.InDelayMs = delayMs;
        st.Sb = sb;
        sb.Completed += (_, _) =>
        {
            if (!ReferenceEquals(st.Sb, sb)) return;
            // On ne l'arrete PAS : elle garde sa valeur finale (= opacite normale) jusqu'au prochain changement (arret dans FadeSwap /
            // ResetFade), pour ne pas recomposer la couche de l'element en toute fin d'animation.
            st.Phase = FadePhase.Idle;
        };
        sb.Begin();
    }

    private static TranslateTransform? GetSlideTransform(UIElement el)
    {
        if (el.RenderTransform is TranslateTransform existing) return existing;
        if (el.RenderTransform == null || (el.RenderTransform is MatrixTransform m && m.Matrix.IsIdentity))
        {
            var created = new TranslateTransform();
            el.RenderTransform = created;
            return created;
        }
        return null;   // l'element a deja une autre transformation : pas de glissement
    }

    private static double EstimateFadeInOpacity(FadeState st)
    {
        double elapsed = Environment.TickCount64 - st.PhaseStart - st.InDelayMs;
        double t = Math.Clamp(elapsed / TrackFadeInMs, 0.0, 1.0);
        return st.BaseOpacity * (1.0 - Math.Pow(1.0 - t, 3.0));
    }

    private static void ResetFade(FadeState st)
    {
        st.WaitToken++;   // une attente d'image en cours ne doit plus rien declencher
        try { st.Prime?.Stop(); } catch { }
        st.Prime = null;
        try { st.Sb?.Stop(); } catch { }
        st.Sb = null;
        st.Phase = FadePhase.Idle;
        st.PendingApply = null;
        st.PendingKey = null;
        st.PendingReady = null;
    }

    private void RunApply(Action? apply)
    {
        if (apply == null) return;
        bool previous = _fadeApplying;
        _fadeApplying = true;
        try { apply(); }
        catch { }
        finally { _fadeApplying = previous; }
    }

    // Rend la main sur un element dont on gardait l'animation (voir la fin du fondu d'entree) : a appeler avant qu'un autre code
    // anime la meme propriete (ex. repli de la cover du lecteur en grosse cover).
    private void ReleaseFadeHold(UIElement el)
    {
        if (_fadeStates.TryGetValue(el, out FadeState? st)) ResetFade(st);
    }

    // Terminee quand l'image de la cover du lecteur est chargee (voir SetPlayerCoverCore) : evite de montrer une cover pas encore decodee.
    private Task _coverReadyTask = Task.CompletedTask;

    // Terminee quand la couleur du lecteur du son courant a ete appliquee (ApplyPlayerBarColor). La premiere fois qu'une cover est vue, sa couleur
    // moyenne se calcule en arriere-plan puis son application (changement de theme des boutons, du volume, de la barre...) occupe l'interface :
    // si cela tombe en pleine apparition de la cover, on le voit (flash). On attend donc que ce travail soit fait AVANT de montrer la cover.
    private TaskCompletionSource? _barColorTcs;
    private string? _barColorTcsTrackId;

    // Cover du lecteur prete a etre montree : image chargee + couleur du lecteur appliquee + interface au repos (les mises a jour
    // de priorite basse de PlayTrack sont passees). Sinon, la premiere fois qu'une cover est vue, ce travail tombe en pleine
    // apparition et provoque un flick noir sur la cover.
    // ---- Pochette du lecteur : la nouvelle cover apparait en fondu PAR-DESSUS l'ancienne ----
    // L'ancienne cover reste dessinee dessous, sans aucun changement, jusqu'a ce que la nouvelle (sur le calque de transition) soit entierement
    // visible. La nouvelle est alors posee dessous, et le calque n'est retire qu'une fois ce dessin fait. A aucun moment l'ecran ne depend
    // d'une image pas encore dessinee : une fois la nouvelle cover montree, l'ancienne ne peut plus reapparaitre (flick).
    private int _coverGhostToken;
    private Storyboard? _coverGhostSb;
    private string? _coverOverlayPending;    // pochette montree par le calque, pas encore posee dessous
    private bool _coverOverlayRevealing;     // le calque est visible a l'ecran (fondu en cours ou termine)

    private FadeState GetFadeState(UIElement el)
    {
        if (!_fadeStates.TryGetValue(el, out FadeState? st))
        {
            st = new FadeState { BaseOpacity = el.Opacity };
            _fadeStates[el] = st;
        }
        return st;
    }

    // Vrai si le changement est pris en charge ici ; faux : l'appelant garde l'ancien fondu (premiere cover, retour de la pochette par defaut...).
    private bool TrySwapPlayerCoverWithGhost(string path)
    {
        try
        {
            Border cover = NowPlayingCoverBorder;
            Border ghost = NowPlayingCoverGhost;
            if (ghost == null) return false;
            FadeState st = GetFadeState(cover);
            if (st.Phase != FadePhase.Idle) return false;   // un ancien fondu est en cours sur la cover : il garde la main
            if (string.Equals(st.ShownKey, path, StringComparison.Ordinal) && cover.Background is ImageBrush) return true;   // deja affichee
            bool canAnimate = cover.IsLoaded && cover.Visibility == Visibility.Visible && cover.ActualWidth > 0 && cover.ActualHeight > 0
                              && !_isNowPlayingModeActive && cover.Opacity > 0.5;
            if (!canAnimate || cover.Background is not ImageBrush oldBrush || oldBrush.ImageSource == null) return false;
            if (!System.IO.File.Exists(path) || new System.IO.FileInfo(path).Length == 0) return false;

            int token = ++_coverGhostToken;
            st.ShownKey = path;
            _ = CrossfadePlayerCoverAsync(path, token);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private async Task CrossfadePlayerCoverAsync(string path, int token)
    {
        try
        {
            Border ghost = NowPlayingCoverGhost;

            // Transition precedente encore visible : on la termine d'un coup (sa cover est posee dessous, le calque reste opaque le temps
            // qu'elle soit dessinee) avant de reutiliser le calque.
            if (_coverOverlayRevealing)
            {
                ghost.Opacity = CoverOverlayEndOpacity;   // valeur de base posee AVANT l'arret de l'animation : aucun trou
                StopCoverOverlayAnimation();
                CommitPendingPlayerCover();
                await WaitCoverRenderedAsync(100);
                if (token != _coverGhostToken) return;   // un son plus recent a pris la place
                _coverOverlayRevealing = false;
            }

            var brush = new ImageBrush { Stretch = Stretch.UniformToFill };
            var opened = new TaskCompletionSource();
            brush.ImageOpened += (_, _) => opened.TrySetResult();
            brush.ImageFailed += (_, _) => opened.TrySetResult();
            ImageSource? loaded = Resona.Services.PlayerCoverCache.TryGet(path);
            if (loaded != null)
            {
                brush.ImageSource = loaded;
                opened.TrySetResult();
            }
            else
            {
                // Repli (pixels pas en memoire) : image chargee depuis le fichier, on attend son ouverture.
                var bitmap = Resona.Services.CoverCacheService.GetBitmap(path, 140);
                brush.ImageSource = bitmap;
                if (bitmap == null || bitmap.PixelWidth > 0) opened.TrySetResult();
            }

            // Calque presque invisible (pas a 0) : sa texture est creee avant le fondu.
            StopCoverOverlayAnimation();
            _coverOverlayPending = path;
            ghost.Background = brush;
            ghost.Opacity = CoverOverlayPrimeOpacity;
            ghost.Visibility = Visibility.Visible;
            _coverReadyTask = opened.Task;

            // Image prete, couleur du lecteur appliquee, interface au repos, puis quelques images reellement rendues.
            Task ready = CoverFullyReadyAsync();
            await Task.WhenAny(ready, Task.Delay(TrackFadeReadyTimeoutMs));
            await WaitCoverRenderedAsync(50);
            if (token != _coverGhostToken) return;

            var anim = new DoubleAnimation
            {
                From = CoverOverlayPrimeOpacity,
                To = CoverOverlayEndOpacity,
                Duration = TimeSpan.FromMilliseconds(TrackFadeInMs),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            Storyboard.SetTarget(anim, ghost);
            Storyboard.SetTargetProperty(anim, "Opacity");
            var sb = new Storyboard();
            sb.Children.Add(anim);
            sb.Completed += (_, _) => { _ = FinishPlayerCoverOverlayAsync(sb, token); };
            _coverGhostSb = sb;
            _coverOverlayRevealing = true;
            sb.Begin();
        }
        catch
        {
            if (token != _coverGhostToken) return;
            CancelPlayerCoverOverlay();
            RunApply(() => SetPlayerCoverCore(path));
        }
    }

    // La nouvelle cover est entierement visible sur le calque (animation gardee, jamais arretee tant qu'il est affiche) : on la pose dessous,
    // et le calque n'est retire qu'apres son dessin. Cette attente ne se voit pas, les deux images sont identiques.
    private async Task FinishPlayerCoverOverlayAsync(Storyboard sb, int token)
    {
        if (token != _coverGhostToken || !ReferenceEquals(_coverGhostSb, sb)) return;
        CommitPendingPlayerCover();
        await WaitCoverRenderedAsync(250);
        if (token != _coverGhostToken) return;
        HideCoverOverlay();
    }

    private void CommitPendingPlayerCover()
    {
        string? path = _coverOverlayPending;
        if (path == null) return;
        _coverOverlayPending = null;
        RunApply(() => SetPlayerCoverCore(path));
    }

    // Abandonne la transition en cours (pochette par defaut, ancien fondu...).
    private void CancelPlayerCoverOverlay()
    {
        _coverGhostToken++;
        _coverOverlayPending = null;
        HideCoverOverlay();
    }

    private void HideCoverOverlay()
    {
        Border ghost = NowPlayingCoverGhost;
        if (ghost != null)
        {
            ghost.Visibility = Visibility.Collapsed;   // d'abord masque, puis arrete : aucune image intermediaire visible
            ghost.Opacity = 0.0;
            ghost.Background = null;
        }
        StopCoverOverlayAnimation();
        _coverOverlayRevealing = false;
    }

    private void StopCoverOverlayAnimation()
    {
        try { _coverGhostSb?.Stop(); } catch { }
        _coverGhostSb = null;
    }

    // Laisse passer un delai reel puis quelques images rendues (le delai seul ne suffit pas si l'interface etait occupee, les images
    // seules passent en quelques millisecondes sur un ecran rapide).
    private static async Task WaitCoverRenderedAsync(int minMs)
    {
        await Task.Delay(minMs);
        await Task.WhenAny(WaitFramesAsync(3), Task.Delay(300));
    }

    private async Task CoverFullyReadyAsync()
    {
        // Hors changement manuel (suivant / precedent), PlayTrack appelle SetPlayerCover AVANT UpdatePlayerBarColorAsync : a cet instant le signal
        // "couleur appliquee" est encore celui du son precedent et PlayerCoverReadyTask n'attendrait rien. On laisse d'abord finir le code
        // synchrone de PlayTrack (file a priorite basse), puis on lit le bon signal.
        await WaitUiIdleAsync();
        await PlayerCoverReadyTask();
        await WaitUiIdleAsync();
    }

    // Terminee quand la file de l'interface a vide ce qui etait deja en attente a priorite basse.
    // Terminee apres `frames` images rendues par le compositeur.
    private static Task WaitFramesAsync(int frames)
    {
        var tcs = new TaskCompletionSource();
        int n = 0;
        EventHandler<object>? handler = null;
        handler = (s, e) =>
        {
            if (++n >= frames)
            {
                CompositionTarget.Rendering -= handler;
                tcs.TrySetResult();
            }
        };
        CompositionTarget.Rendering += handler;
        return tcs.Task;
    }

    private Task WaitUiIdleAsync()
    {
        var tcs = new TaskCompletionSource();
        try
        {
            if (!DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => tcs.TrySetResult()))
                tcs.TrySetResult();
        }
        catch
        {
            tcs.TrySetResult();
        }
        return tcs.Task;
    }

    private Task PlayerCoverReadyTask()
    {
        Task bar = (_barColorTcs != null && _barColorTcsTrackId == _nowPlayingId) ? _barColorTcs.Task : Task.CompletedTask;
        return Task.WhenAll(_coverReadyTask, bar);
    }

    // ---- Barre de lecture : s'etire / se retracte en douceur quand les nouveaux textes changent sa largeur ----
    // La colonne de gauche (cover + textes) a une largeur automatique : un titre plus long ou plus court change la largeur de la barre de
    // progression d'un coup. Meme technique que le repli de la cover : la mise en page change tout de suite, puis l'ecart visuel est
    // resorbe par une animation de ScaleX (origine = bord droit, qui ne bouge pas), sans nouveau calcul de mise en page.
    private const int ProgressAdaptMs = 340;
    private long _barAdaptUntil;
    private long _barAdaptSuppressUntil;
    private Storyboard? _progressAdaptSb;
    private bool _progressAdaptActive;
    private double _progressAdaptFrom = 1.0;
    private long _progressAdaptStart;

    private void AttachProgressRowAdapt()
    {
        PlayerProgressRow.SizeChanged += PlayerProgressRow_SizeChangedAdapt;
    }

    // Echelle visuelle courante (une animation de transformation tourne sur le compositeur : on l'estime avec le temps ecoule).
    private double CurrentProgressAdaptScale()
    {
        if (!_progressAdaptActive) return 1.0;
        double t = Math.Clamp((Environment.TickCount64 - _progressAdaptStart) / (double)ProgressAdaptMs, 0.0, 1.0);
        return _progressAdaptFrom + (1.0 - _progressAdaptFrom) * (1.0 - Math.Pow(1.0 - t, 3.0));
    }

    private void PlayerProgressRow_SizeChangedAdapt(object sender, SizeChangedEventArgs e)
    {
        try
        {
            long now = Environment.TickCount64;
            // Seulement juste apres un changement de son (pas pendant un redimensionnement de la fenetre, ni pendant le repli de la cover).
            if (now > _barAdaptUntil || now < _barAdaptSuppressUntil) return;

            double oldW = e.PreviousSize.Width, newW = e.NewSize.Width;
            if (oldW <= 1.0 || newW <= 1.0 || Math.Abs(oldW - newW) < 1.0) return;

            // On repart de ce qui est reellement affiche (une adaptation precedente peut etre en cours) : pas de saut.
            double from = Math.Clamp(CurrentProgressAdaptScale() * (oldW / newW), 0.5, 2.0);

            _progressAdaptSb?.Stop();
            PlayerProgressRowScale.ScaleX = from;

            var anim = new DoubleAnimation
            {
                From = from,
                To = 1.0,
                Duration = TimeSpan.FromMilliseconds(ProgressAdaptMs),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            Storyboard.SetTarget(anim, PlayerProgressRowScale);
            Storyboard.SetTargetProperty(anim, "ScaleX");
            var sb = new Storyboard();
            sb.Children.Add(anim);
            sb.Completed += (_, _) =>
            {
                if (!ReferenceEquals(_progressAdaptSb, sb)) return;
                _progressAdaptActive = false;
                PlayerProgressRowScale.ScaleX = 1.0;   // valeur de base alignee sur la valeur finale (l'animation, elle, reste en place)
            };
            _progressAdaptSb = sb;
            _progressAdaptFrom = from;
            _progressAdaptStart = now;
            _progressAdaptActive = true;
            sb.Begin();
        }
        catch
        {
            // Cosmetique
        }
    }

    private void ReleaseProgressAdaptHold()
    {
        try { _progressAdaptSb?.Stop(); } catch { }
        _progressAdaptSb = null;
        _progressAdaptActive = false;
        PlayerProgressRowScale.ScaleX = 1.0;
    }

    // ---- Couleur du degrade de la barre du lecteur : fondu d'une couleur a l'autre ----

    private GradientStop? _barStartStop;
    private Storyboard? _barStartSb;

    // `stop` = premier point (couleur de la cover) du degrade qui vient d'etre pose sur la barre. Il demarre sur la couleur
    // actuellement affichee (en cours de fondu ou finale) et rejoint la nouvelle couleur en douceur.
    private void AnimateGradientStart(GradientStop stop, Windows.UI.Color to)
    {
        try
        {
            Windows.UI.Color? from = _barStartStop?.Color;   // lu AVANT d'arreter l'ancien fondu : c'est la couleur reellement affichee
            _barStartSb?.Stop();
            _barStartSb = null;
            _barStartStop = stop;

            if (from == null || from.Value == to)
            {
                stop.Color = to;   // premier son, ou meme couleur
                return;
            }

            stop.Color = from.Value;
            var anim = new ColorAnimation
            {
                From = from.Value,
                To = to,
                Duration = TimeSpan.FromMilliseconds(TrackColorTweenMs),
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut },
                EnableDependentAnimation = true   // la couleur d'un point de degrade n'est pas animable par le compositeur
            };
            Storyboard.SetTarget(anim, stop);
            Storyboard.SetTargetProperty(anim, "Color");
            var sb = new Storyboard();
            sb.Children.Add(anim);
            _barStartSb = sb;
            sb.Completed += (_, _) =>
            {
                if (!ReferenceEquals(_barStartSb, sb)) return;
                sb.Stop();
                stop.Color = to;
                _barStartSb = null;
            };
            sb.Begin();
        }
        catch
        {
            stop.Color = to;
        }
    }

    // Teinte du mini lecteur : meme principe (uniquement sur un pinceau a nous, jamais sur une ressource de theme partagee).
    private SolidColorBrush? _miniTintBrush;
    private Storyboard? _miniTintSb;

    private void TweenBorderBackground(Border border, Windows.UI.Color to)
    {
        try
        {
            if (_miniTintBrush != null && ReferenceEquals(border.Background, _miniTintBrush) && border.IsLoaded && border.ActualWidth > 0)
            {
                Windows.UI.Color from = _miniTintBrush.Color;
                if (from == to) return;
                _miniTintSb?.Stop();
                _miniTintBrush.Color = from;
                var anim = new ColorAnimation
                {
                    From = from,
                    To = to,
                    Duration = TimeSpan.FromMilliseconds(TrackColorTweenMs),
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut },
                    EnableDependentAnimation = true
                };
                Storyboard.SetTarget(anim, _miniTintBrush);
                Storyboard.SetTargetProperty(anim, "Color");
                var sb = new Storyboard();
                sb.Children.Add(anim);
                _miniTintSb = sb;
                SolidColorBrush brush = _miniTintBrush;
                sb.Completed += (_, _) =>
                {
                    if (!ReferenceEquals(_miniTintSb, sb)) return;
                    sb.Stop();
                    brush.Color = to;
                    _miniTintSb = null;
                };
                sb.Begin();
                return;
            }

            _miniTintSb?.Stop();
            _miniTintSb = null;
            _miniTintBrush = new SolidColorBrush(to);
            border.Background = _miniTintBrush;
        }
        catch
        {
            border.Background = new SolidColorBrush(to);
        }
    }
}
