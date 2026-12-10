/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2019 University of Washington - Seattle, WA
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
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Xml.Serialization;
using Grpc.Core;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Skyline.Model.Koina;
using pwiz.Skyline.Model.Koina.Communication;
using pwiz.Skyline.Model.Koina.Config;
using pwiz.Skyline.Model.Koina.Models;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTestConnected
{
    [TestClass]
    public class KoinaConfigTest : AbstractUnitTestEx
    {
        // With a 30 second ping deadline, enough attempts to ride out a Koina hang of a few minutes
        private const int RETRY_COUNT = 10;

        /// <summary>
        /// Tests that a connection can successfully be made to the server specified in KoinaConfig.GetKoinaConfig().
        /// </summary>
        [TestMethod, NoParallelTesting(TestExclusionReason.DOCKER_ROOT_CERTS)]
        public void TestKoinaConnection()
        {
            if (!HasKoinaServer())
            {
                return;
            }
            KoinaConfig.GetKoinaConfig().CallWithClient(client =>
            {
                Assert.IsTrue(TestClient(client));
            });
        }

        public bool TestClient(KoinaPredictionClient client)
        {
            for(int i=0; i < RETRY_COUNT; i++)
            {
                try
                {
                    KoinaIntensityModel.GetInstance(KoinaIntensityModel.Models.First()).Ping(client, CancellationToken.None, KOINA_PING_TIMEOUT);
                    KoinaRetentionTimeModel.GetInstance(KoinaRetentionTimeModel.Models.First()).Ping(client, CancellationToken.None, KOINA_PING_TIMEOUT);
                    return true;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine(ex.ToString());
                }

                // Wait a bit and try again
                Thread.Sleep(1000);
            }

            return false;
        }

        /// <summary>
        /// Tests that a call to a Koina server that never answers fails at its deadline, instead of
        /// waiting until the server gives up, which takes Koina's gateway 5 minutes when its model
        /// server is stuck.
        /// </summary>
        [TestMethod]
        public void TestKoinaCallDeadline()
        {
            // Connections to this listener succeed (the OS completes them from the backlog), but
            // nothing ever answers on them.
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                var silentServer = new KoinaConfig
                {
                    Server = @"127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port,
                    RequireSsl = false
                };
                var stopwatch = Stopwatch.StartNew();
                silentServer.CallWithClient(client =>
                    AssertEx.ThrowsException<KoinaException>(() => KoinaIntensityModel.GetInstance(KoinaIntensityModel.Models.First()).Ping(client, CancellationToken.None, TimeSpan.FromSeconds(2)), ex =>
                    {
                        Assert.IsInstanceOfType(ex.InnerException, typeof(RpcException));
                        Assert.AreEqual(StatusCode.DeadlineExceeded, ((RpcException)ex.InnerException).StatusCode);
                    }));
                AssertEx.IsTrue(stopwatch.Elapsed < TimeSpan.FromSeconds(60),
                    $@"Call to a silent server took {stopwatch.Elapsed.TotalSeconds:F0} seconds to fail");
            }
            finally
            {
                listener.Stop();
            }
        }

        /// <summary>
        /// Tests that the KoinaConfig class can round-trip in XML serialization.
        /// Also, outputs the XML serialization text so that you can see what it is supposed to look like.
        /// </summary>
        [TestMethod]
        public void TestKoinaConfigSerialization()
        {
            var koinaConfig = new KoinaConfig()
            {
                Server = "myhost",
                ClientCertificate = @"-----BEGIN CERTIFICATE-----
Stuff
-----END CERTIFICATE-----
",
                ClientKey = @"-----BEGIN RSA PRIVATE KEY-----
Other Stuff
-----END RSA PRIVATE KEY-----
",
                RootCertificate = @"-----BEGIN CERTIFICATE-----
Even More Stuff
-----END CERTIFICATE-----
"

            };
            var xmlSerializer = new XmlSerializer(typeof(KoinaConfig));
            var myStream = new MemoryStream();
            xmlSerializer.Serialize(myStream, koinaConfig);
            myStream.Seek(0, SeekOrigin.Begin);
            var roundTrip = xmlSerializer.Deserialize(myStream);
            Assert.IsInstanceOfType(roundTrip, typeof(KoinaConfig));
            try
            {
                TestContext.WriteLine(Encoding.UTF8.GetString(myStream.ToArray()));
            }
            catch
            {
                // ignore possible TargetInvocationException:NotImplementedException
            }
        }

        [TestMethod]
        public void TestGetKoinaConfig()
        {
            var koinaConfig = KoinaConfig.GetKoinaConfig();
            Assert.IsNotNull(koinaConfig);
            Assert.IsFalse(string.IsNullOrEmpty(koinaConfig.Server));
        }
    }
}
