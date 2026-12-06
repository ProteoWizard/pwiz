/*
 * Original author: Matt Chambers <matt.chambers42 .@. gmail.com>
 *
 * Copyright 2024 Matt Chambers
 *
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at
 *
 *     http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 */

using pwiz.CommonMsData.RemoteApi;
using pwiz.CommonMsData.RemoteApi.Unifi;
using pwiz.CommonMsData.RemoteApi.WatersConnect;

namespace MSConvertGUI;

/// <summary>The kinds of remote account MSConvertGUI can browse and convert from.</summary>
internal enum RemoteAccountKind
{
    Unifi,
    WatersConnect
}

/// <summary>
/// The values of the account form, and the account they make. Kept apart from the window so the
/// defaults and the client settings each kind of account gets can be tested.
/// </summary>
internal sealed class RemoteAccountFields
{
    /// <summary>
    /// MSConvertGUI's Waters Connect defaults. Same as <see cref="WatersConnectAccount.DEFAULT"/>
    /// except ClientId uses the resource-owner client from DEV_DEFAULT — MSConvertGUI is
    /// browse-only and doesn't need the "method-develop" client that gates method development.
    /// </summary>
    public static readonly WatersConnectAccount MSCONVERT_WATERS_CONNECT_DEFAULT =
        WatersConnectAccount.DEFAULT.ChangeClientId(WatersConnectAccount.DEV_DEFAULT.ClientId);

    public RemoteAccountKind Kind { get; set; }
    public string ServerUrl { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public string Alias { get; set; } = string.Empty;
    public string IdentityServer { get; set; } = string.Empty;
    public string ClientScope { get; set; } = string.Empty;
    public string ClientSecret { get; set; } = string.Empty;
    public string ClientId { get; set; } = string.Empty;

    public static RemoteAccountFields FromAccount(RemoteAccount account)
    {
        var fields = new RemoteAccountFields
        {
            Kind = account is WatersConnectAccount ? RemoteAccountKind.WatersConnect : RemoteAccountKind.Unifi,
            ServerUrl = account.ServerUrl ?? string.Empty,
            Username = account.Username ?? string.Empty,
            Password = account.Password ?? string.Empty,
            Alias = account.AccountAlias ?? string.Empty,
        };
        if (account is UnifiAccount unifiAccount)
        {
            fields.IdentityServer = unifiAccount.IdentityServer ?? string.Empty;
            fields.ClientScope = unifiAccount.ClientScope ?? string.Empty;
            fields.ClientSecret = unifiAccount.ClientSecret ?? string.Empty;
            fields.ClientId = unifiAccount.ClientId ?? string.Empty;
        }
        else if (account is WatersConnectAccount wcAccount)
        {
            fields.IdentityServer = wcAccount.IdentityServer ?? string.Empty;
            fields.ClientScope = wcAccount.ClientScope ?? string.Empty;
            fields.ClientSecret = wcAccount.ClientSecret ?? string.Empty;
            fields.ClientId = wcAccount.ClientId ?? string.Empty;
        }
        return fields;
    }

    /// <summary>
    /// The fields of a new account of <paramref name="kind"/>. Outside a development build only
    /// ClientId is filled in: IdentityServer is derived from the server URL at save time if blank,
    /// and ClientScope/ClientSecret are environment-specific, so the user enters them. A development
    /// build fills in the test servers, with credentials from UNIFI_USERNAME/UNIFI_PASSWORD or
    /// WC_USERNAME/WC_PASSWORD.
    /// </summary>
    public static RemoteAccountFields NewAccount(RemoteAccountKind kind, bool isDevEnvironment)
    {
        if (!isDevEnvironment)
        {
            return new RemoteAccountFields
            {
                Kind = kind,
                ClientId = (kind == RemoteAccountKind.Unifi ? UnifiAccount.DEFAULT.ClientId : MSCONVERT_WATERS_CONNECT_DEFAULT.ClientId) ?? string.Empty,
            };
        }

        if (kind == RemoteAccountKind.Unifi)
        {
            var defaults = UnifiAccount.DEFAULT;
            return new RemoteAccountFields
            {
                Kind = kind,
                ServerUrl = defaults.ServerUrl,
                Username = Environment.GetEnvironmentVariable("UNIFI_USERNAME") ?? "msconvert",
                Password = Environment.GetEnvironmentVariable("UNIFI_PASSWORD") ?? string.Empty,
                Alias = "UNIFI Demo",
                IdentityServer = defaults.IdentityServer ?? string.Empty,
                ClientScope = defaults.ClientScope ?? string.Empty,
                ClientSecret = defaults.ClientSecret ?? string.Empty,
                ClientId = defaults.ClientId ?? string.Empty,
            };
        }

        var wcDefaults = WatersConnectAccount.DEV_DEFAULT;
        return new RemoteAccountFields
        {
            Kind = kind,
            ServerUrl = wcDefaults.ServerUrl,
            Username = Environment.GetEnvironmentVariable("WC_USERNAME") ?? "skyline",
            Password = Environment.GetEnvironmentVariable("WC_PASSWORD") ?? string.Empty,
            Alias = "Waters Connect Dev",
            IdentityServer = wcDefaults.IdentityServer ?? string.Empty,
            ClientScope = wcDefaults.ClientScope ?? string.Empty,
            ClientSecret = wcDefaults.ClientSecret ?? string.Empty,
            ClientId = wcDefaults.ClientId ?? string.Empty,
        };
    }

    /// <summary>The account the fields describe. Blank advanced fields keep the account type's defaults.</summary>
    public RemoteAccount ToAccount(bool isDevEnvironment)
    {
        string serverUrl = ServerUrl.Trim();
        string username = Username.Trim();
        string identityServer = IdentityServer.Trim();
        string clientScope = ClientScope.Trim();
        string clientSecret = ClientSecret.Trim();
        string clientId = ClientId.Trim();

        RemoteAccount account;
        if (Kind == RemoteAccountKind.Unifi)
        {
            var unifiAccount = new UnifiAccount(serverUrl, username, Password);
            if (!string.IsNullOrEmpty(identityServer))
                unifiAccount = unifiAccount.ChangeIdentityServer(identityServer);
            if (!string.IsNullOrEmpty(clientScope))
                unifiAccount = unifiAccount.ChangeClientScope(clientScope);
            if (!string.IsNullOrEmpty(clientSecret))
                unifiAccount = unifiAccount.ChangeClientSecret(clientSecret);
            if (!string.IsNullOrEmpty(clientId))
                unifiAccount = unifiAccount.ChangeClientId(clientId);
            account = unifiAccount;
        }
        else
        {
            account = CreateWatersConnectAccount(serverUrl, username, Password, isDevEnvironment,
                identityServer, clientScope, clientSecret, clientId);
        }

        string alias = Alias.Trim();
        if (!string.IsNullOrEmpty(alias))
            account.AccountAlias = alias;
        return account;
    }

    /// <summary>
    /// Creates a WatersConnectAccount from user-provided values. The constructor derives
    /// IdentityServer from serverUrl by default; client settings come from DEV_DEFAULT or DEFAULT
    /// depending on the environment, but can be overridden by non-empty parameter values.
    /// </summary>
    public static WatersConnectAccount CreateWatersConnectAccount(
        string serverUrl, string username, string password, bool isDevEnvironment,
        string? identityServer = null, string? clientScope = null, string? clientSecret = null, string? clientId = null)
    {
        var defaults = isDevEnvironment ? WatersConnectAccount.DEV_DEFAULT : MSCONVERT_WATERS_CONNECT_DEFAULT;
        var account = new WatersConnectAccount(serverUrl, username, password)
            .ChangeClientScope(string.IsNullOrWhiteSpace(clientScope) ? defaults.ClientScope : clientScope)
            .ChangeClientSecret(string.IsNullOrWhiteSpace(clientSecret) ? defaults.ClientSecret : clientSecret)
            .ChangeClientId(string.IsNullOrWhiteSpace(clientId) ? defaults.ClientId : clientId);
        if (!string.IsNullOrWhiteSpace(identityServer))
            account = account.ChangeIdentityServer(identityServer);
        return account;
    }

    /// <summary>The label the account list shows for an account.</summary>
    public static string FormatAccountDisplay(RemoteAccount account)
    {
        string type = account is UnifiAccount ? "UNIFI" : account is WatersConnectAccount ? "Waters Connect" : "Unknown";
        return $"[{type}] {account.AccountAlias} ({account.Username}@{account.ServerUrl})";
    }

    /// <summary>True when running from a development build's output folder.</summary>
    public static bool IsDevEnvironment() => IsDevBuildDirectory(Environment.ProcessPath ?? string.Empty);

    /// <summary>
    /// True for an SDK build's output folder, bin\[platform\]Debug|Release\&lt;framework&gt; (an x64
    /// build adds the platform folder); false for an installed or copied app.
    /// </summary>
    public static bool IsDevBuildDirectory(string exePath)
    {
        string configDir = Path.GetDirectoryName(Path.GetDirectoryName(exePath) ?? string.Empty) ?? string.Empty;
        string config = Path.GetFileName(configDir);
        if (!config.Equals("Debug", StringComparison.OrdinalIgnoreCase) && !config.Equals("Release", StringComparison.OrdinalIgnoreCase))
            return false;
        string parentDir = Path.GetDirectoryName(configDir) ?? string.Empty;
        return IsBinDirectory(parentDir) || IsBinDirectory(Path.GetDirectoryName(parentDir) ?? string.Empty);
    }

    private static bool IsBinDirectory(string dir) => Path.GetFileName(dir).Equals("bin", StringComparison.OrdinalIgnoreCase);
}
