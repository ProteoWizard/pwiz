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

using System.Collections.Concurrent;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Pwiz.Gui.DataSources;
using pwiz.CommonMsData.RemoteApi;
using pwiz.CommonMsData.RemoteApi.Unifi;
using pwiz.CommonMsData.RemoteApi.WatersConnect;

namespace MSConvertGUI.TestConnected;

[TestClass]
public class RemoteAccountTest
{
    [ClassInitialize]
    public static void ClassInitialize(TestContext context)
    {
        MSConvertRemoteAccountServices.Initialize();
    }

    #region UNIFI Tests

    private static UnifiAccount GetUnifiTestAccount()
    {
        var password = Environment.GetEnvironmentVariable("UNIFI_PASSWORD");
        if (string.IsNullOrWhiteSpace(password))
            Assert.Inconclusive("UNIFI_PASSWORD environment variable not set");
        var username = Environment.GetEnvironmentVariable("UNIFI_USERNAME") ?? "msconvert";
        return (UnifiAccount) UnifiAccount.DEFAULT.ChangeUsername(username).ChangePassword(password);
    }

    [TestMethod]
    public void UnifiConnectAndBrowseTest()
    {
        var account = GetUnifiTestAccount();

        using var session = RemoteSession.CreateSession(account);
        var contents = FetchContents(session, account.GetRootUrl());
        Assert.AreNotEqual(0, contents.Count, "UNIFI root should have at least one folder");
        foreach (var item in contents)
        {
            Assert.IsFalse(string.IsNullOrEmpty(item.Label), "Item should have a label");
            Assert.IsFalse(string.IsNullOrEmpty(item.Type), "Item should have a type");
        }
    }

    [TestMethod]
    public void UnifiAccountSerializationTest()
    {
        VerifyAccountRoundTrip(GetUnifiTestAccount());
    }

    [TestMethod]
    public void UnifiBrowseToSampleResultsTest()
    {
        var account = GetUnifiTestAccount();

        // Registered so GetAuthenticatedUrl can find it through RemoteAccountStorage.
        MSConvertRemoteAccountServices.INSTANCE.AddAccount(account);
        try
        {
            using var session = RemoteSession.CreateSession(account);
            var currentUrl = account.GetRootUrl();
            var pathParts = new[] { "Company", "Demo Department", "Peptides" };
            foreach (var pathPart in pathParts)
            {
                var contents = FetchContents(session, currentUrl);
                var folder = contents.FirstOrDefault(c => c.Label == pathPart);
                Assert.IsNotNull(folder, "Expected folder '{0}' at {1}. Found: {2}",
                    pathPart, currentUrl, string.Join(", ", contents.Select(c => c.Label).Take(10)));
                var folderUrl = folder.MsDataFileUri as RemoteUrl;
                Assert.IsNotNull(folderUrl);
                currentUrl = folderUrl;
            }

            var samples = FetchContents(session, currentUrl);
            Assert.AreNotEqual(0, samples.Count, "Expected sample results in {0}. Got 0 items.", string.Join("/", pathParts));

            // UNIFI labels may include the well position or replicate.
            var sample = samples.FirstOrDefault(c => c.Label.Contains("Hi3_ClpB_MSe", StringComparison.Ordinal));
            Assert.IsNotNull(sample, "Expected sample containing 'Hi3_ClpB_MSe' in test folder. Found: " +
                                     string.Join(", ", samples.Select(c => c.Label).Take(10)));

            var url = sample.MsDataFileUri as UnifiUrl;
            Assert.IsNotNull(url, "Sample should have a UnifiUrl");

            var authUrl = url.GetAuthenticatedUrl();
            Assert.IsFalse(string.IsNullOrEmpty(authUrl), "Authenticated URL should not be empty");
            Assert.IsTrue(authUrl.Contains(account.Username, StringComparison.Ordinal), "URL should contain username");
        }
        finally
        {
            MSConvertRemoteAccountServices.INSTANCE.RemoveAccount(account);
        }
    }

    #endregion

    #region Waters Connect Tests

    private const string DEV_SERVER_URL = @"https://devconnect.waters.com:48444";
    private static readonly string[] WatersConnectTestFolder = { "Company", "Skyline", "SmallMolOptimization", "Scheduled" };

    private static WatersConnectAccount GetWatersConnectTestAccount()
    {
        var password = Environment.GetEnvironmentVariable("WC_PASSWORD");
        if (string.IsNullOrWhiteSpace(password))
            Assert.Inconclusive("WC_PASSWORD environment variable not set");
        var username = Environment.GetEnvironmentVariable("WC_USERNAME") ?? "skyline";
        // The account window's creation path, to verify the URL is applied correctly.
        return RemoteAccountFields.CreateWatersConnectAccount(DEV_SERVER_URL, username, password, isDevEnvironment: true);
    }

    [TestMethod]
    public void WatersConnectConnectAndBrowseTest()
    {
        var account = GetWatersConnectTestAccount();

        using var session = RemoteSession.CreateSession(account);
        var contents = FetchContents(session, account.GetRootUrl());
        Assert.AreNotEqual(0, contents.Count, "Waters Connect root should have at least one folder");

        // Browsing into a folder must not fail; the folder may be empty.
        var firstFolder = contents.FirstOrDefault(c => c.Type == "folder" || c.Type == "File Folder");
        if (firstFolder?.MsDataFileUri is RemoteUrl folderUrl)
            FetchContents(session, folderUrl);
    }

    [TestMethod]
    public void WatersConnectAccountSerializationTest()
    {
        VerifyAccountRoundTrip(GetWatersConnectTestAccount());
    }

    [TestMethod]
    public void WatersConnectAccountCreationTest()
    {
        // A URL that differs from both DEV_DEFAULT and DEFAULT, to prove the parameter is used.
        const string customUrl = @"https://custom-test-server:48444";
        const string username = "testuser";
        const string password = "testpass";

        var devAccount = RemoteAccountFields.CreateWatersConnectAccount(customUrl, username, password, isDevEnvironment: true);
        Assert.AreEqual(customUrl, devAccount.ServerUrl, "Dev: ServerUrl should match user input");
        Assert.AreEqual(username, devAccount.Username);
        Assert.AreEqual(password, devAccount.Password);
        Assert.AreEqual(WatersConnectAccount.DEV_DEFAULT.ClientScope, devAccount.ClientScope, "Dev: ClientScope");
        Assert.AreEqual(WatersConnectAccount.DEV_DEFAULT.ClientSecret, devAccount.ClientSecret, "Dev: ClientSecret");
        Assert.AreEqual(WatersConnectAccount.DEV_DEFAULT.ClientId, devAccount.ClientId, "Dev: ClientId");
        Assert.AreEqual(@"https://custom-test-server:48333", devAccount.IdentityServer,
            "Dev: IdentityServer should be derived from serverUrl");

        var prodAccount = RemoteAccountFields.CreateWatersConnectAccount(customUrl, username, password, isDevEnvironment: false);
        Assert.AreEqual(customUrl, prodAccount.ServerUrl, "Prod: ServerUrl should match user input");
        Assert.AreEqual(username, prodAccount.Username);
        Assert.AreEqual(password, prodAccount.Password);
        var mscDefault = RemoteAccountFields.MSCONVERT_WATERS_CONNECT_DEFAULT;
        Assert.AreEqual(mscDefault.ClientScope, prodAccount.ClientScope, "Prod: ClientScope");
        Assert.AreEqual(mscDefault.ClientSecret, prodAccount.ClientSecret, "Prod: ClientSecret");
        Assert.AreEqual(mscDefault.ClientId, prodAccount.ClientId, "Prod: ClientId");
        Assert.AreEqual(@"https://custom-test-server:48333", prodAccount.IdentityServer,
            "Prod: IdentityServer should be derived from serverUrl");

        const string customIdentityServer = @"https://custom-identity:48333";
        const string customScope = "custom-scope";
        const string customSecret = "custom-secret";
        const string customClientId = "custom-client-id";
        var customAccount = RemoteAccountFields.CreateWatersConnectAccount(customUrl, username, password, isDevEnvironment: false,
            identityServer: customIdentityServer, clientScope: customScope, clientSecret: customSecret, clientId: customClientId);
        Assert.AreEqual(customIdentityServer, customAccount.IdentityServer, "Custom: IdentityServer override");
        Assert.AreEqual(customScope, customAccount.ClientScope, "Custom: ClientScope override");
        Assert.AreEqual(customSecret, customAccount.ClientSecret, "Custom: ClientSecret override");
        Assert.AreEqual(customClientId, customAccount.ClientId, "Custom: ClientId override");

        // Blank overrides fall back to the defaults instead of overwriting them with nothing.
        var fallbackAccount = RemoteAccountFields.CreateWatersConnectAccount(customUrl, username, password, isDevEnvironment: false,
            identityServer: "  ", clientScope: "", clientSecret: null, clientId: "   ");
        Assert.AreEqual(@"https://custom-test-server:48333", fallbackAccount.IdentityServer,
            "Fallback: IdentityServer should be derived from serverUrl when override is blank");
        Assert.AreEqual(mscDefault.ClientScope, fallbackAccount.ClientScope, "Fallback: ClientScope should use default when override is blank");
        Assert.AreEqual(mscDefault.ClientSecret, fallbackAccount.ClientSecret, "Fallback: ClientSecret should use default when override is null");
        Assert.AreEqual(mscDefault.ClientId, fallbackAccount.ClientId, "Fallback: ClientId should use default when override is blank");
    }

    /// <summary>The Open Data Source window's browser lists the injections of a Waters Connect folder.</summary>
    [TestMethod]
    public void WatersConnectBrowserTest()
    {
        var account = GetWatersConnectTestAccount();

        var previousContext = SynchronizationContext.Current;
        using var context = new QueueSynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            using var browser = new DataSourceBrowser(new ExtensionSourceClassifier(ReaderList.FullReaderList.FileExtensionsByType())) { SupportsRemote = true };
            var errors = new List<string>();
            browser.ErrorOccurred += errors.Add;
            browser.RemoteAccounts = new RemoteAccount[] { account };

            var targetUrl = account.GetRootUrl().ChangePathParts(WatersConnectTestFolder);
            browser.Navigate(targetUrl);
            context.RunUntil(() => !browser.IsBusy || errors.Count > 0, TimeSpan.FromSeconds(30));
            Assert.AreEqual(0, errors.Count, string.Join(Environment.NewLine, errors));
            Assert.IsFalse(browser.IsBusy, "Timed out waiting for remote data");

            var names = browser.Entries.Select(entry => entry.Name).ToList();
            var injection = browser.Entries.FirstOrDefault(entry => entry.Name.StartsWith("ID33140", StringComparison.Ordinal));
            Assert.IsNotNull(injection, "Expected injection ID33140. Found: " + string.Join(", ", names.Take(10)));
            Assert.IsTrue(injection.IsSource, "ID33140 should be a data source, not a folder");
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    #endregion

    #region Helper methods

    /// <summary>The account is stored by the remote account services, matched by its URL, and removed again.</summary>
    private static void VerifyAccountRoundTrip(RemoteAccount account)
    {
        var services = MSConvertRemoteAccountServices.INSTANCE;
        var originalCount = services.GetRemoteAccountList().Count;

        services.AddAccount(account);
        try
        {
            Assert.AreEqual(originalCount + 1, services.GetRemoteAccountList().Count);
            var found = account.GetRootUrl().FindMatchingAccount();
            Assert.IsNotNull(found, "Should find matching account for root URL");
            Assert.AreEqual(account.ServerUrl, found.ServerUrl);
            Assert.AreEqual(account.Username, found.Username);
        }
        finally
        {
            services.RemoveAccount(account);
        }
        Assert.AreEqual(originalCount, services.GetRemoteAccountList().Count);
    }

    private static List<RemoteItem> FetchContents(RemoteSession session, RemoteUrl url)
    {
        for (int retry = 0; retry < 30; retry++)
        {
            if (session.AsyncFetchContents(url, out var exception))
                break;
            if (exception != null)
                throw new AssertFailedException("Remote server error: " + exception.Message, exception);
            Thread.Sleep(1000);
        }
        return session.ListContents(url).ToList();
    }

    /// <summary>
    /// Stands in for the UI thread: callbacks the browser posts wait in a queue until the test
    /// runs them, on the test's own thread.
    /// </summary>
    private sealed class QueueSynchronizationContext : SynchronizationContext, IDisposable
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = new();

        public void Dispose() => _queue.Dispose();

        public override void Post(SendOrPostCallback d, object? state) => _queue.Add((d, state));

        /// <summary>Runs posted callbacks until <paramref name="done"/> or the timeout.</summary>
        public void RunUntil(Func<bool> done, TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (!done())
            {
                var remaining = deadline - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero || !_queue.TryTake(out var item, remaining))
                    return;
                item.Callback(item.State);
            }
        }
    }

    #endregion
}
