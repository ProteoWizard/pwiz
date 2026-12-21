/*
 * Original author: Matt Chambers <matt.chambers42 .at. gmail.com>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2026 University of Washington - Seattle, WA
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
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using TestRunnerLib;

namespace TestRunner
{
    /// <summary>
    /// Makes sure Windows Firewall lets the Docker workers connect to this TestRunner. Without an
    /// inbound rule for it, the workers start but never connect, and the host worker quietly runs
    /// every test itself. An interactive user is asked by Windows the first time TestRunner
    /// listens, so there a missing rule only earns a note. On a build agent nobody answers that
    /// prompt, and an unanswered prompt leaves block rules behind, so there TestRunner adds the
    /// rule itself when it may, and otherwise stops, before it listens, with the command that
    /// adds it.
    /// </summary>
    internal static class WorkerFirewall
    {
        private const string RULE_NAME = @"Skyline TestRunner parallel workers";

        // Values from the Windows Firewall API (icftypes.h)
        private const int NET_FW_RULE_DIR_IN = 1;
        private const int NET_FW_ACTION_BLOCK = 0;
        private const int NET_FW_ACTION_ALLOW = 1;
        private const int NET_FW_IP_PROTOCOL_TCP = 6;
        private const int NET_FW_IP_PROTOCOL_ANY = 256;
        private const int NET_FW_PROFILE2_ALL = 0x7FFFFFFF;
        private static readonly int[] PROFILE_BITS = { 1, 2, 4 }; // Domain, private, public

        public static void EnsureWorkersCanConnect()
        {
            var testRunnerExe = Path.GetFullPath(Environment.ProcessPath!);
            dynamic policy;
            var blockRules = new List<string>();
            bool allowed = false;
            try
            {
                policy = Activator.CreateInstance(Type.GetTypeFromProgID(@"HNetCfg.FwPolicy2")!)!;
                int currentProfiles = policy.CurrentProfileTypes;
                if (!PROFILE_BITS.Any(bit => (currentProfiles & bit) != 0 && (bool) policy.FirewallEnabled[bit]))
                    return;

                foreach (dynamic rule in policy.Rules)
                {
                    string applicationName = rule.ApplicationName;
                    if (!rule.Enabled || rule.Direction != NET_FW_RULE_DIR_IN || string.IsNullOrEmpty(applicationName))
                        continue;
                    int protocol = rule.Protocol;
                    if (protocol != NET_FW_IP_PROTOCOL_TCP && protocol != NET_FW_IP_PROTOCOL_ANY)
                        continue;
                    // A rule for a network profile not in use does nothing, block or allow
                    if ((rule.Profiles & currentProfiles) == 0)
                        continue;
                    if (!string.Equals(Environment.ExpandEnvironmentVariables(applicationName), testRunnerExe, StringComparison.OrdinalIgnoreCase))
                        continue;
                    int action = rule.Action;
                    if (action == NET_FW_ACTION_BLOCK)
                        blockRules.Add(rule.Name);
                    else if (action == NET_FW_ACTION_ALLOW)
                        allowed = true;
                }
            }
            catch (Exception e)
            {
                // The Windows Firewall service stopped, or another firewall in charge: no rules to
                // check, which is no reason to refuse a run that may well work.
                Console.WriteLine($"Could not read the Windows Firewall rules ({e.Message}), so whether Docker " +
                                  @"workers can connect to TestRunner is not checked.");
                return;
            }

            // A block rule wins over any allow rule, and Windows does not ask again while it is there
            if (blockRules.Count > 0)
            {
                throw new InvalidOperationException(
                    $"Windows Firewall blocks Docker workers from connecting to {testRunnerExe} " +
                    $"(inbound block rules: {string.Join(@", ", blockRules.Distinct())}). " +
                    @"Windows adds these when its prompt to allow TestRunner goes unanswered or is refused. " +
                    @"Delete them in Windows Defender Firewall with Advanced Security, Inbound Rules, and run again. " +
                    RunTests.GETTING_PARALLEL_TESTING_WORKING);
            }
            if (allowed)
                return;

            try
            {
                dynamic rule = Activator.CreateInstance(Type.GetTypeFromProgID(@"HNetCfg.FWRule")!)!;
                rule.Name = RULE_NAME;
                rule.Description = @"Lets the Docker workers of a parallel Skyline test run connect to TestRunner.";
                rule.ApplicationName = testRunnerExe;
                rule.Protocol = NET_FW_IP_PROTOCOL_TCP;
                rule.Direction = NET_FW_RULE_DIR_IN;
                rule.Action = NET_FW_ACTION_ALLOW;
                // The containers sit on the Docker NAT network, a subnet of the host's vEthernet (nat)
                rule.RemoteAddresses = @"LocalSubnet";
                rule.Profiles = NET_FW_PROFILE2_ALL;
                rule.Enabled = true;
                policy.Rules.Add(rule);
                Console.WriteLine($"Added Windows Firewall rule \"{RULE_NAME}\" so Docker workers can connect to {testRunnerExe}.");
                return;
            }
            catch (Exception e) when (e is UnauthorizedAccessException || e is COMException)
            {
                // Adding a rule takes administrator rights
            }

            var addRuleCommand = $"netsh advfirewall firewall add rule name=\"{RULE_NAME}\" dir=in action=allow " +
                                 $"protocol=TCP program=\"{testRunnerExe}\" remoteip=localsubnet";
            if (IsUnattended())
            {
                throw new InvalidOperationException(
                    $"Windows Firewall has no rule letting Docker workers connect to {testRunnerExe}, and this " +
                    @"process cannot add one, since that takes administrator rights. Without it the workers would " +
                    @"start but never connect, and the host would run every test itself. Add the rule from an " +
                    $"elevated prompt:{Environment.NewLine}  {addRuleCommand}{Environment.NewLine}" +
                    RunTests.GETTING_PARALLEL_TESTING_WORKING);
            }
            Console.WriteLine($"Windows Firewall has no rule for {testRunnerExe} yet. When Windows asks, allow it, " +
                              @"or the Docker workers cannot connect. To add the rule instead, from an elevated prompt:");
            Console.WriteLine($"  {addRuleCommand}");
        }

        /// <summary>
        /// Whether no one will see the prompt Windows shows when TestRunner first listens: a build
        /// agent, or a process outside an interactive session.
        /// </summary>
        private static bool IsUnattended()
        {
            return !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(@"TEAMCITY_VERSION")) ||
                   !Environment.UserInteractive;
        }
    }
}
