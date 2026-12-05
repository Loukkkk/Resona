using Microsoft.UI.Dispatching;
using Microsoft.Windows.AppLifecycle;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace Resona
{
    public static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            WinRT.ComWrappersSupport.InitializeComWrappers();
            bool isRedirect = DecideRedirection();
            if (!isRedirect)
            {
                Microsoft.UI.Xaml.Application.Start((p) =>
                {
                    var context = new DispatcherQueueSynchronizationContext(
                        DispatcherQueue.GetForCurrentThread());
                    SynchronizationContext.SetSynchronizationContext(context);
                    new App();
                });
            }
        }

        private static bool DecideRedirection()
        {
            bool isRedirect = false;
            AppActivationArguments args = AppInstance.GetCurrent().GetActivatedEventArgs();
#if DEBUG
            // Debug : on prend la premiere cle libre (instance 1, 2, 3...), pour pouvoir lancer plusieurs instances en meme temps
            // (et la Release a cote). Chaque instance a ses propres donnees : Resona-Dev, Resona-Dev-2, Resona-Dev-3...
            AppInstance keyInstance = null!;
            for (int i = 1; i <= 8; i++)
            {
                string suffix = i == 1 ? "" : "-" + i;
                keyInstance = AppInstance.FindOrRegisterForKey("ResonaMainInstance-Dev" + suffix);
                if (keyInstance.IsCurrent) { AppPaths.InstanceSuffix = suffix; break; }
            }
#else
            // Test a deux sur le meme PC : avec RESONA_DATA_DIR (dossier de donnees isole, donc identite propre), cette instance a sa propre cle
            // et peut tourner a cote de la Resona normale. Sans la variable : comportement inchange (une seule instance).
            string? isolatedData = Environment.GetEnvironmentVariable("RESONA_DATA_DIR");
            string instanceKey = string.IsNullOrWhiteSpace(isolatedData)
                ? "ResonaMainInstance"
                : "ResonaMainInstance-" + Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(isolatedData.Trim().ToLowerInvariant()))).Substring(0, 12);
            AppInstance keyInstance = AppInstance.FindOrRegisterForKey(instanceKey);
#endif

            if (keyInstance.IsCurrent)
            {
                keyInstance.Activated += OnActivated;
            }
            else
            {
                isRedirect = true;
                keyInstance.RedirectActivationToAsync(args).AsTask().Wait();
            }

            return isRedirect;
        }

        private static void OnActivated(object sender, AppActivationArguments args)
        {
            // Son / dossier ouvert depuis Windows (double-clic, "Ouvrir avec Resona") pendant que Resona tourne deja :
            // la 2e instance nous transmet sa ligne de commande avant de se fermer.
            try
            {
                if (args.Kind == ExtendedActivationKind.Launch
                    && args.Data is Windows.ApplicationModel.Activation.ILaunchActivatedEventArgs launch)
                {
                    ExternalOpenService.SubmitFromCommandLine(launch.Arguments);
                }
            }
            catch (Exception ex) { Resona.Services.LogService.Write("ExternalOpen", ex, "Activation redirigee"); }

            App.MainWindowInstance?.DispatcherQueue.TryEnqueue(() =>
            {
                var window = App.MainWindowInstance;
                if (window != null)
                {
                    var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
                    App.ShowWindow(hwnd, 9); // SW_RESTORE
                    App.SetForegroundWindow(hwnd);
                    window.AppWindow.Show(true);
                    window.AppWindow.MoveInZOrderAtTop();
                    App.TrayIcon?.Hide();
                }
            });
        }
    }
}
