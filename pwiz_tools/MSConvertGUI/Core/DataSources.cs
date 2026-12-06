/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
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

using pwiz.CommonMsData;
using pwiz.CommonMsData.RemoteApi;
using pwiz.CommonMsData.RemoteApi.Unifi;
using pwiz.CommonMsData.RemoteApi.WatersConnect;

namespace MSConvertGUI;

/// <summary>
/// What MSConvertGUI accepts as an input: a local file or folder a reader recognizes, a remote
/// account item (<see cref="RemoteUrl"/>), or a typed http(s)/waters_connect address.
/// </summary>
internal static class DataSources
{
    public static bool IsNetworkSource(object dataSource)
    {
        string text = dataSource.ToString() ?? string.Empty;
        return dataSource is RemoteUrl ||
               text.StartsWith("http://", StringComparison.InvariantCultureIgnoreCase) ||
               text.StartsWith("https://", StringComparison.InvariantCultureIgnoreCase) ||
               text.StartsWith(WatersConnectUrl.UrlPrefix, StringComparison.InvariantCultureIgnoreCase);
    }

    /// <summary>The name of the source's format, or empty when no reader recognizes it.</summary>
    public static string IdentifySource(object dataSource)
    {
        if (dataSource is RemoteUrl)
            return DataSourceUtil.TYPE_WATERS_RAW; // remote sources are Waters data
        if (dataSource is MsDataFilePath msDataFilePath)
            return ReaderList.FullReaderList.identify(msDataFilePath.FilePath);
        if (dataSource is CredentialUrl credentialUrl)
            return ReaderList.FullReaderList.identify(credentialUrl.Url);
        string text = dataSource.ToString() ?? string.Empty;
        if (text.StartsWith(WatersConnectUrl.UrlPrefix, StringComparison.InvariantCultureIgnoreCase))
            return DataSourceUtil.TYPE_WATERS_RAW; // a typed waters_connect path, resolved at conversion time
        return ReaderList.FullReaderList.identify(text);
    }

    /// <summary>The local path a source stands for, or its text when it is not local.</summary>
    public static string GetPath(object dataSource)
    {
        return dataSource is MsDataFilePath msDataFilePath ? msDataFilePath.FilePath : dataSource.ToString() ?? string.Empty;
    }

    /// <summary>True when the source exists (or is remote), some reader recognizes it, and it is
    /// not already in <paramref name="existingSources"/>.</summary>
    public static bool IsValidSource(object? dataSource, IEnumerable<object> existingSources)
    {
        if (dataSource == null || string.IsNullOrEmpty(dataSource.ToString()))
            return false;
        if (existingSources.Contains(dataSource))
            return false;
        if (dataSource is RemoteUrl)
            return true;
        string sourcePath = GetPath(dataSource);
        return (IsNetworkSource(dataSource) || File.Exists(sourcePath) || Directory.Exists(sourcePath)) &&
               !string.IsNullOrEmpty(IdentifySource(dataSource));
    }

    /// <summary>A typed source as the file list holds it: a URL with credentials is listed without them.</summary>
    public static object FromText(string text)
    {
        return (object?) CredentialUrl.TryCreate(text) ?? text;
    }

    /// <summary>The string <see cref="MainLogic"/> reads the source from: authenticated for remote
    /// items, with credentials for a typed URL, the path for a local file.</summary>
    public static string ToWorkItem(object item)
    {
        return item switch
        {
            UnifiUrl unifiUrl => unifiUrl.GetAuthenticatedUrl(),
            WatersConnectUrl wcUrl => wcUrl.GetAuthenticatedUrl(),
            MsDataFilePath msDataFilePath => msDataFilePath.FilePath,
            CredentialUrl credentialUrl => credentialUrl.Url,
            _ => item.ToString() ?? string.Empty,
        };
    }

    /// <summary>What the file list shows for a source.</summary>
    public static string GetDisplayText(object item)
    {
        return item is MsDataFilePath msDataFilePath ? msDataFilePath.FilePath : item.ToString() ?? string.Empty;
    }
}
