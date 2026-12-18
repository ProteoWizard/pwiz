/*
 * Original author: Don Marsh <donmarsh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2012 University of Washington - Seattle, WA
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
using System.Collections;
using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace pwiz.SkylineTestUtil
{
    // MSTest 3.x reshaped the abstract TestContext: Write/WriteLine replace the old
    // timer/data members, and Properties is the only data bag. TestRunner only needs the
    // outcome + a property dictionary; the rest are no-ops.
    public class TestRunnerContext : TestContext
    {
        /// <summary>
        /// TestContext property whose mere presence marks this process as a parallel test client.
        /// Shared so that the tests reading it cannot drift from the name written here - they silently
        /// always read false when they do.
        /// </summary>
        public const string PARALLEL_TEST_PROPERTY = "ParallelTest";

        private readonly Dictionary<string, object> _dictionary = new Dictionary<string, object>();

        public bool HasPassed { get; set; }

        public override UnitTestOutcome CurrentTestOutcome => HasPassed ? UnitTestOutcome.Passed : base.CurrentTestOutcome;

        public override IDictionary Properties => _dictionary;

        public override void AddResultFile(string fileName) { }

        public override void Write(string message) { }

        public override void Write(string format, params object[] args) { }

        public override void WriteLine(string message) { }

        public override void WriteLine(string format, params object[] args) { }
    }

    /// <summary>
    /// Test method attribute which specifies a test will be skipped until the given date.
    /// Note that the constructor expects a string explaining why the test is skipped.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class SkipTestUntilAttribute : Attribute
    {
        public DateTime SkipTestUntil { get; private set; }
        public string Reason { get; private set; } // Reason for declaring test as unsuitable for parallel use

        public SkipTestUntilAttribute(int year, int month, int day, string reason)
        {
            SkipTestUntil = new DateTime(year, month, day);
            Reason = reason; // Usually one of the strings in TestExclusionReason
        }
    }

}
