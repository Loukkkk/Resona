using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Resona.Models;
using Resona.Services;

namespace Resona.Social;

/// <summary>
/// Deploie le serveur de presence (server/presence/src/index.js, embarque dans l'application) sur le compte Cloudflare de
/// l'utilisateur, directement par l'API REST : pas de Node.js, pas de wrangler, pas de ligne de commande.
/// La cle d'acces Cloudflare n'est utilisee que le temps du deploiement : elle n'est ni enregistree ni journalisee.
/// </summary>
public static class CloudflareDeployer
{
    public const string ScriptName = "resona-presence";
    private const string Api = "https://api.cloudflare.com/client/v4";
    private const string CompatibilityDate = "2025-09-01";   // identique a server/presence/wrangler.toml

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(90) };

    private static string T(string fr, string en) => Strings.Current.IsFr ? fr : en;

    /// <summary>Creation de compte Cloudflare, dans la langue de l'application.</summary>
    public static string SignupUrl => "https://dash.cloudflare.com/sign-up?lang=" + (Strings.Current.IsFr ? "fr-FR" : "en-US");

    /// <summary>Page de creation de cle d'acces, avec les droits deja coches : Workers Scripts (Edit) + Account Settings (Read).</summary>
    public const string TokenUrl =
        "https://dash.cloudflare.com/profile/api-tokens?permissionGroupKeys=" +
        "%5B%7B%22key%22%3A%22workers_scripts%22%2C%22type%22%3A%22edit%22%7D%2C%7B%22key%22%3A%22account_settings%22%2C%22type%22%3A%22read%22%7D%5D" +
        "&accountId=%2A&zoneId=all&name=Resona";

    private sealed record Reply(HttpStatusCode Status, JsonNode? Root, bool Ok);

    private static async Task<Reply> SendAsync(string token, HttpMethod method, string path, HttpContent? body, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(method, Api + path) { Content = body };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
        string text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        JsonNode? root = null;
        try { root = JsonNode.Parse(text); } catch { }
        bool success = true;
        try { if (root?["success"] is JsonNode s) success = s.GetValue<bool>(); } catch { }
        return new Reply(resp.StatusCode, root, resp.IsSuccessStatusCode && success);
    }

    private static Exception Failure(Reply r, string step)
    {
        string detail = "";
        try
        {
            var errs = r.Root?["errors"]?.AsArray();
            if (errs != null && errs.Count > 0)
                detail = string.Join(" ; ", errs.Select(e => $"{e?["message"]} ({e?["code"]})"));
        }
        catch { }
        if (r.Status == HttpStatusCode.Unauthorized || r.Status == HttpStatusCode.Forbidden)
            return new InvalidOperationException(step + " : " + T(
                "Cloudflare refuse la clé d'accès (clé invalide, ou droits insuffisants). Recrée-la avec le lien de l'étape 2 en gardant les permissions pré-remplies.",
                "Cloudflare rejected the access key (invalid key or missing permissions). Create it again with the step 2 link and keep the pre-filled permissions.")
                + (detail.Length > 0 ? " [" + detail + "]" : ""));
        return new InvalidOperationException(step + " : " + (detail.Length > 0 ? detail : "HTTP " + (int)r.Status));
    }

    /// <summary>Deploie (ou met a jour) le serveur et renvoie son adresse "wss://.../ws".</summary>
    public static async Task<string> DeployAsync(string token, IProgress<string>? progress, CancellationToken ct)
    {
        token = (token ?? "").Trim();
        if (token.Length == 0) throw new InvalidOperationException(T("Clé d'accès manquante.", "Missing access key."));

        // 1. Compte
        progress?.Report(T("Connexion à Cloudflare…", "Connecting to Cloudflare…"));
        var acc = await SendAsync(token, HttpMethod.Get, "/accounts?per_page=20", null, ct);
        if (!acc.Ok) throw Failure(acc, T("Lecture du compte", "Reading the account"));
        string? accountId = null;
        try { var arr = acc.Root?["result"]?.AsArray(); if (arr != null && arr.Count > 0) accountId = arr[0]?["id"]?.GetValue<string>(); } catch { }
        if (string.IsNullOrEmpty(accountId))
            throw new InvalidOperationException(T(
                "Aucun compte Cloudflare trouvé avec cette clé (la permission « Account Settings : Read » est nécessaire).",
                "No Cloudflare account found for this key (the 'Account Settings: Read' permission is required)."));

        // 2. Sous-domaine workers.dev du compte (cree au besoin)
        progress?.Report(T("Préparation de ton adresse workers.dev…", "Preparing your workers.dev address…"));
        string sub = await EnsureSubdomainAsync(token, accountId, ct);

        // 3. Envoi du code du serveur (avec la migration Durable Object si c'est la premiere fois)
        progress?.Report(T("Envoi du serveur…", "Uploading the server…"));
        string js = LoadWorkerSource();
        var settings = await SendAsync(token, HttpMethod.Get, $"/accounts/{accountId}/workers/scripts/{ScriptName}/settings", null, ct);
        bool exists = settings.Ok;

        var up = await UploadAsync(token, accountId, js, withMigration: !exists, ct);
        if (!up.Ok)
        {
            Reply? retry = null;
            if (!exists) retry = await UploadAsync(token, accountId, js, withMigration: false, ct);   // le script existait peut-etre deja
            if (retry == null || !retry.Ok) throw Failure(up, T("Envoi du serveur", "Uploading the server"));
        }

        // 4. Adresse publique
        progress?.Report(T("Activation de l'adresse publique…", "Turning on the public address…"));
        var body = new StringContent(new JsonObject { ["enabled"] = true, ["previews_enabled"] = false }.ToJsonString(), Encoding.UTF8, "application/json");
        var pub = await SendAsync(token, HttpMethod.Post, $"/accounts/{accountId}/workers/scripts/{ScriptName}/subdomain", body, ct);
        if (!pub.Ok) throw Failure(pub, T("Activation de l'adresse", "Turning on the address"));

        string host = $"{ScriptName}.{sub}.workers.dev";

        // 5. Attente que la nouvelle adresse reponde (la propagation DNS peut prendre une minute)
        progress?.Report(T("Vérification du serveur (peut prendre jusqu'à une minute)…", "Checking the server (can take up to a minute)…"));
        await WaitUntilUpAsync("https://" + host + "/", ct);

        return "wss://" + host + "/ws";
    }

    private static async Task<Reply> UploadAsync(string token, string accountId, string js, bool withMigration, CancellationToken ct)
    {
        var meta = new JsonObject
        {
            ["main_module"] = "index.js",
            ["compatibility_date"] = CompatibilityDate,
            ["bindings"] = new JsonArray
            {
                new JsonObject { ["type"] = "durable_object_namespace", ["name"] = "HUB", ["class_name"] = "Hub" }
            }
        };
        if (withMigration)
            meta["migrations"] = new JsonObject { ["new_tag"] = "v1", ["new_sqlite_classes"] = new JsonArray { JsonValue.Create("Hub") } };

        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(meta.ToJsonString(), Encoding.UTF8, "application/json"), "metadata");
        var part = new ByteArrayContent(Encoding.UTF8.GetBytes(js));
        part.Headers.ContentType = new MediaTypeHeaderValue("application/javascript+module");
        form.Add(part, "index.js", "index.js");
        return await SendAsync(token, HttpMethod.Put, $"/accounts/{accountId}/workers/scripts/{ScriptName}", form, ct);
    }

    private static async Task<string> EnsureSubdomainAsync(string token, string accountId, CancellationToken ct)
    {
        var get = await SendAsync(token, HttpMethod.Get, $"/accounts/{accountId}/workers/subdomain", null, ct);
        if (get.Status == HttpStatusCode.Unauthorized || get.Status == HttpStatusCode.Forbidden) throw Failure(get, T("Lecture de l'adresse workers.dev", "Reading the workers.dev address"));
        string? existing = null;
        try { if (get.Ok) existing = get.Root?["result"]?["subdomain"]?.GetValue<string>(); } catch { }
        if (!string.IsNullOrEmpty(existing)) return existing!;

        // Pas encore de sous-domaine : on en reserve un (nom unique au monde, d'ou le suffixe aleatoire).
        Reply? last = null;
        for (int i = 0; i < 5; i++)
        {
            string candidate = "resona-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant();
            var content = new StringContent(new JsonObject { ["subdomain"] = candidate }.ToJsonString(), Encoding.UTF8, "application/json");
            last = await SendAsync(token, HttpMethod.Put, $"/accounts/{accountId}/workers/subdomain", content, ct);
            if (last.Ok) return candidate;
            if (last.Status == HttpStatusCode.Unauthorized || last.Status == HttpStatusCode.Forbidden) break;
        }
        throw Failure(last!, T("Création de l'adresse workers.dev", "Creating the workers.dev address"));
    }

    private static async Task WaitUntilUpAsync(string url, CancellationToken ct)
    {
        using var probe = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        for (int i = 0; i < 12; i++)
        {
            try
            {
                string text = await probe.GetStringAsync(url, ct).ConfigureAwait(false);
                if (text.Contains("resona-presence", StringComparison.Ordinal)) return;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { }
            try { await Task.Delay(5000, ct).ConfigureAwait(false); } catch (OperationCanceledException) { throw; }
        }
        // Pas de reponse apres ~1 min : on continue quand meme, l'application retente toute seule de se connecter.
    }

    private static string LoadWorkerSource()
    {
        using var s = typeof(CloudflareDeployer).Assembly.GetManifestResourceStream("presence-worker.js")
            ?? throw new InvalidOperationException("presence-worker.js introuvable dans l'application.");
        using var r = new StreamReader(s, Encoding.UTF8);
        return r.ReadToEnd();
    }
}
