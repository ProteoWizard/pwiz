/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.6) <noreply .at. anthropic.com>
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
using Newtonsoft.Json.Linq;
using pwiz.PanoramaClient;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.Skyline.Properties;

namespace pwiz.Skyline.Model.Util
{
    /// <summary>
    /// What uploading a document to a Panorama server needs to know of folders, and says when it fails.
    /// </summary>
    public static class PanoramaUpload
    {
        /// <summary>
        /// The question to ask about a document the server could not import: whether to go and look at it there.
        /// </summary>
        public static string GetErrorMessage(PanoramaImportErrorException panoramaEx)
        {
            if (panoramaEx.JobCancelled)
            {
                return UtilResources
                    .AbstractPanoramaPublishClient_UploadSharedZipFile_Document_import_was_cancelled_on_the_server__Would_you_like_to_go_to_Panorama_;
            }
            var importError = string.Format(
                UtilResources.AbstractPanoramaPublishClient_UploadSharedZipFile_An_import_error_occurred_on_the_Panorama_server__0__,
                panoramaEx.ServerUrl);
            var question = UtilResources.AbstractPanoramaPublishClient_UploadSharedZipFile_Would_you_like_to_go_to_Panorama_;
            if (string.IsNullOrWhiteSpace(panoramaEx.Error))
                return TextUtil.SpaceSeparate(importError, question);
            return TextUtil.LineSeparate(importError, string.Format(Resources.Error___0_, panoramaEx.Error), string.Empty, question);
        }

        /// <summary>
        /// The address of the folder a document was uploaded to, for the document to remember, or null when it
        /// is not a valid one.
        /// </summary>
        public static Uri GetFolderUri(IPanoramaClient panoramaClient, string folderPath)
        {
            var uriString = panoramaClient.ServerUri + folderPath;
            // EscapeDataString is NOT the replacement here: this escapes a whole absolute URI, and
            // percent-encoding its "://" would make the IsWellFormedUriString check below fail.
            // Retiring this properly means composing the Uri instead of escaping a built string.
#pragma warning disable SYSLIB0013
            uriString = Uri.EscapeUriString(uriString);
#pragma warning restore SYSLIB0013
            // cant do Uri.isWellFormed because of port and ip
            return Uri.IsWellFormedUriString(uriString, UriKind.Absolute) ? new Uri(uriString) : null;
        }

        /// <summary>
        /// The folder to ask the server about for the address a document was uploaded to before.
        /// </summary>
        public static string GetFolderToQuery(PanoramaServer server, Uri savedUri)
        {
            // get folder path without the context path
            return PanoramaServer.GetFolderPath(server, savedUri).TrimEnd('/').TrimStart('/');
        }

        /// <summary>
        /// The server-relative path to upload to for the address a document was uploaded to before, or null when
        /// the folder the server describes is another one or cannot be uploaded to.
        /// </summary>
        public static string GetServerRelativePath(JToken folders, Uri savedUri)
        {
            var folderPath = savedUri.AbsolutePath;
            // Validate folder path matches
            // EscapeDataString is NOT the replacement here: folderPath is a URI AbsolutePath, so its
            // '/' separators have to survive escaping or the Contains match can never succeed.
            // Retiring this properly means building the comparison from Uri parts.
#pragma warning disable SYSLIB0013
            if (folders?[@"path"] == null || !folderPath.Contains(Uri.EscapeUriString(folders[@"path"].ToString())))
#pragma warning restore SYSLIB0013
                return null; // Folder path mismatch

            // Validate upload permissions
            if (!(PanoramaUtil.HasUploadPermissions(folders) && PanoramaUtil.HasTargetedMsModule(folders)))
                return null; // No upload permissions

            // Return the server-relative path for upload
            var serverRelativePath = folders[@"path"].ToString() + '/';
            return serverRelativePath.TrimStart('/');
        }
    }
}
