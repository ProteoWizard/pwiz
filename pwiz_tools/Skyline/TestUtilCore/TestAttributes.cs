/*
 * Original author: Brendan MacLean <brendanx .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2009 University of Washington - Seattle, WA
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

namespace pwiz.SkylineTestUtil
{
    /// <summary>
    /// Test method attribute which excludes the test from SkylineTester's list of tutorial L10N checks.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
    public sealed class NoLocalizationAttribute : Attribute
    {
    }

    [AttributeUsage(AttributeTargets.Method)]
    public sealed class MinidumpLeakThresholdAttribute : Attribute
    {
        public MinidumpLeakThresholdAttribute(int thresholdMB)
        {
            ThresholdMB = thresholdMB;
        }

        public int ThresholdMB { get; private set; }
    }

    /// <summary>
    /// Test method attribute which specifies a test is not suitable for use with Unicode paths
    /// N.B. it's usually better to fix the test than to exclude it from Unicode testing
    /// The problem is that some external tool or library doesn't handle Unicode properly. We deal with
    /// that by passing windows 8.3 short paths in arguments to such tools where Skyline invokes them.
    /// 
    /// Note that the constructor expects a string explaining why a test is unsuitable for use with Unicode 
    /// </summary>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
    public sealed class NoUnicodeTestingAttribute : Attribute
    {
        public string Reason { get; private set; } // Reason for declaring test as unsuitable for unicode

        public NoUnicodeTestingAttribute(string reason)
        {
            Reason = reason; // e.g. "Invokes external tool that doesn't handle unicode"
        }

    }

    /// <summary>
    /// Test method attribute which specifies a test is not suitable for parallel testing
    /// (e.g. memory hungry or writes to the filesystem outside of the test's working directory)
    /// Note that the constructor expects a string explaining why a test is unsuitable for parallel use 
    /// </summary>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
    public sealed class NoParallelTestingAttribute : Attribute
    {
        public string Reason { get; private set; } // Reason for declaring test as unsuitable for parallel use

        public NoParallelTestingAttribute(string reason)
        {
            Reason = reason; // Usually one of the strings in TestExclusionReason
        }

    }

    /// <summary>
    /// Test method attribute naming downloaded test data the test uses in place: the persistent
    /// files extracted beside its zip (see <see cref="AbstractUnitTest.TestFilesPersistent"/>), in the
    /// downloads folder every worker of a parallel run shares. TestRunner never runs two tests
    /// naming the same data at once, on the host or on a worker, so a test whose vendor reader
    /// needs exclusive access to those files, or that writes beside them, can still run on a
    /// worker. A test naming data no other test names is still kept from running in two languages
    /// at once.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
    public sealed class ExclusiveTestDataAttribute : Attribute
    {
        public ExclusiveTestDataAttribute(params string[] names)
        {
            Names = names; // Usually the zip's name without its extension
        }

        public string[] Names { get; private set; }
    }

    // Some common reasons for excluding test from nightly and/or parallel testing
    //
    // CONSIDER: in future we might want more find-grained test exclusion handling
    // For example RESOURCE_INTENSIVE tests might actually work in parallel with beefier workers.
    // VENDOR_FILE_LOCKING and SHARED_DIRECTORY_WRITE tests can often run on workers instead with
    // ExclusiveTestDataAttribute naming the data they share.
    public class TestExclusionReason
    {
        public const string RESOURCE_INTENSIVE = "Resource heavy test, best to run on server instead of worker";
        public const string EXCESSIVE_TIME = "Requires more time than can be justified in nightly tests";
        public const string VENDOR_FILE_LOCKING = "Vendor readers require exclusive read access";
        public const string SHARED_DIRECTORY_WRITE = "Requires write access to directory shared by all workers";
        public const string ZIP_INSIDE_ZIP = "ZIP inside ZIP does not seem to work on MACS2";
        public const string DOCKER_ROOT_CERTS = "Docker runners do not yet have access to the root certificates needed for Koina";
        public const string DOCKER_JAVA_FREETYPE = "Java cannot load its freetype.dll in Docker runners, which EncyclopeDia needs for its plots";
        public const string DOCKER_VENDOR_READ = "A vendor reader reads the test's data differently in Docker runners (e.g. a scan ID not found)";
        public const string WEB_BROWSER_USE = "WebBrowser class throws UnauthorizedAccessException on Wine";
    }

    /// <summary>
    /// Test method attribute which specifies a test is not suitable for automated nightly testing
    /// (e.g. memory hungry or excessively time consuming)
    /// </summary>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
    public sealed class NoNightlyTestingAttribute : Attribute
    {
        public string Reason { get; private set; } // Reason for declaring test as unsuitable for Nightly

        public NoNightlyTestingAttribute(string reason)
        {
            Reason = reason; // Usually one of the strings in TestExclusionReason
        }

    }
}
