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
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using pwiz.Common.SystemUtil;

namespace pwiz.PanoramaClient
{
    /// <summary>
    /// A folder of a Panorama server, from the JSON the server describes its folders with.
    /// </summary>
    public class PanoramaFolder
    {
        // JSON property name constants for folder structure
        public const string JSON_PROP_CHILDREN = @"children";
        public const string JSON_PROP_NAME = @"name";
        public const string JSON_PROP_PATH = @"path";
        public const string JSON_PROP_TITLE = @"title";
        public const string JSON_PROP_PARENT_PATH = @"parentPath";
        public const string JSON_PROP_PARENT_ID = @"parentId";
        public const string JSON_PROP_MODULE_PROPERTIES = @"moduleProperties";
        public const string JSON_PROP_EFFECTIVE_VALUE = @"effectiveValue";
        public const string JSON_PROP_LIBRARY = @"Library";
        public const string JSON_PROP_LIBRARY_PROTEIN = @"LibraryProtein";

        // Properties that should not be copied when wrapping folder responses
        private static readonly string[] DO_NOT_COPY_PROPERTIES =
        {
            JSON_PROP_NAME,
            JSON_PROP_PATH,
            JSON_PROP_TITLE,
            JSON_PROP_CHILDREN,
            JSON_PROP_PARENT_PATH,
            JSON_PROP_PARENT_ID
        };

        private PanoramaFolder(PanoramaServer server, JToken json)
        {
            Server = server;
            Name = (string)json[JSON_PROP_NAME];
            Path = (string)json[JSON_PROP_PATH];
            IsTargetedMs = PanoramaUtil.HasTargetedMsModule(json);
            // User can only upload to folders where TargetedMS is an active module.
            CanUpload = IsTargetedMs && PanoramaUtil.HasUploadPermissions(json);
        }

        public PanoramaServer Server { get; }
        public string Name { get; }

        /// <summary>The path of the folder on the server, as "/MacCoss/Project".</summary>
        public string Path { get; }

        public bool IsTargetedMs { get; }
        public bool CanUpload { get; }
        public IReadOnlyList<PanoramaFolder> Children { get; private set; }

        /// <summary>
        /// The JSON of the folders of a server, or of the folder the server's address names with those beneath it.
        /// </summary>
        public static JToken LoadJson(IPanoramaClient client, PanoramaServer server, IProgressMonitor progressMonitor,
            IProgressStatus progressStatus)
        {
            // Request folders from server, using its FolderPath which may be null for the entire server
            var json = client.GetInfoForFolders(server.FolderPath, progressMonitor, progressStatus);

            // If FolderPath is set, wrap the response to include the folder path as the root node, as the server
            // returned only its children
            if (!string.IsNullOrEmpty(server.FolderPath) && json != null)
                json = WrapFolderResponse(json, server.FolderPath, server.URI);
            return json;
        }

        /// <summary>
        /// The folders beneath the one described which the user can read, or with <paramref name="forUpload"/>
        /// those the user can upload to and the folders on the way to them.
        /// </summary>
        public static IReadOnlyList<PanoramaFolder> GetSubFolders(PanoramaServer server, JToken json, bool forUpload)
        {
            var folders = new List<PanoramaFolder>();
            foreach (var subFolder in json[JSON_PROP_CHILDREN]?.Children() ?? Enumerable.Empty<JToken>())
            {
                // Subfolders of a folder without read permissions are left out too, even if they have them
                if (!forUpload && !PanoramaUtil.HasReadPermissions(subFolder))
                    continue;
                var folder = new PanoramaFolder(server, subFolder) { Children = GetSubFolders(server, subFolder, forUpload) };
                if (!forUpload || folder.CanUpload || folder.Children.Count > 0)
                    folders.Add(folder);
            }
            return folders;
        }

        /// <summary>
        /// Wraps a folder response JSON to include the specified folder path as a nested tree structure.
        /// This is needed when requesting a specific folder, as the server returns only that folder's children,
        /// not the folder itself or its parent folders.
        /// 
        /// For example, if folderPath = "SkylineTest/Part1/Part2", this builds:
        ///   SkylineTest (path: "/SkylineTest", parentPath: "/")
        ///     Part1 (path: "/SkylineTest/Part1", parentPath: "/SkylineTest")
        ///       Part2 (path: "/SkylineTest/Part1/Part2", parentPath: "/SkylineTest/Part1")
        ///         [actual response children]
        /// 
        /// Note: folderPath is assumed to be URL-encoded (e.g., "Panorama%20Public"). Each segment
        /// is decoded before being used in the JSON structure.
        /// </summary>
        public static JToken WrapFolderResponse(JToken folderJson, string folderPath, Uri baseServerUri)
        {
            if (folderJson == null)
                return null;

            // Build the folder tree structure
            var (rootFolder, leafFolder) = BuildFolderTree(folderPath);
            
            if (rootFolder == null || leafFolder == null)
                return folderJson;
            
            // Copy moduleProperties and other properties from the first child if available
            // This ensures the leaf folder (and all parent folders) have the same properties as their children
            // This is critical for effectivePermissions - synthetic folders need this to pass HasReadPermissions check
            if (folderJson[JSON_PROP_CHILDREN] is JArray childrenArray && childrenArray.Count > 0)
            {
                if (childrenArray[0] is JObject firstChild)
                {
                    // Propagate properties from first child to all folders in the path (root to leaf)
                    // This ensures all synthetic folders have effectivePermissions and other required properties
                    PropagatePropertiesToAllFolders(rootFolder, leafFolder, firstChild);
                }
            }
            
            // The children of the leaf folder are the children returned by the server
            leafFolder[JSON_PROP_CHILDREN] = folderJson[JSON_PROP_CHILDREN]?.DeepClone() ?? new JArray();

            return WrapFolderResponse(folderJson, rootFolder);
        }

        /// <summary>
        /// Builds a nested folder tree structure from a folder path.
        /// 
        /// For example, if folderPath = "SkylineTest/Part1/Part2", this builds:
        ///   SkylineTest (path: "/SkylineTest", parentPath: "/")
        ///     Part1 (path: "/SkylineTest/Part1", parentPath: "/SkylineTest")
        ///       Part2 (path: "/SkylineTest/Part1/Part2", parentPath: "/SkylineTest/Part1")
        /// 
        /// Note: folderPath is assumed to be URL-encoded (e.g., "Panorama%20Public"). Each segment
        /// is decoded before being used in the JSON structure.
        /// </summary>
        /// <param name="folderPath">The folder path (URL-encoded, e.g., "Panorama%20Public" or "SkylineTest/Part1/Part2")</param>
        /// <returns>A tuple of (rootFolder, leafFolder) where rootFolder is the top-level folder node
        /// and leafFolder is the deepest folder node in the tree</returns>
        private static (JObject rootFolder, JObject leafFolder) BuildFolderTree(string folderPath)
        {
            // Split folderPath into segments and decode each one
            // folderPath is server.FolderPath which is URL-encoded (e.g., "Panorama%20Public" or "SkylineTest/Part1/Part2")
            var encodedSegments = folderPath.Split('/');
            var decodedSegments = encodedSegments.Select(Uri.UnescapeDataString).ToArray();

            if (decodedSegments.Length == 0)
                return (null, null);

            JObject rootFolder = null;
            JObject currentFolder = null;
            string currentPath = string.Empty;

            // Build nested structure from root to leaf
            foreach (var segmentName in decodedSegments)
            {
                var segmentPath = currentPath.Length == 0 ? @"/" + segmentName : currentPath + @"/" + segmentName;

                var folderNode = new JObject();
                folderNode[JSON_PROP_NAME] = segmentName;
                folderNode[JSON_PROP_PATH] = segmentPath;
                folderNode[JSON_PROP_TITLE] = segmentName;
                folderNode[JSON_PROP_PARENT_PATH] = currentPath.Length == 0 ? @"/" : currentPath;
                folderNode[JSON_PROP_CHILDREN] = new JArray(); // Will be populated with children

                // Add this folder as a child of the previous folder (or track as root if first iteration)
                if (currentFolder == null)
                {
                    // This is the root segment - track it separately
                    rootFolder = folderNode;
                }
                else
                {
                    // Add as child of previous folder
                    var childrenArray = currentFolder[JSON_PROP_CHILDREN] as JArray;
                    childrenArray?.Add(folderNode);
                }

                // Move to next level
                currentFolder = folderNode;
                currentPath = segmentPath;
            }

            return (rootFolder, currentFolder);
        }

        private static JToken WrapFolderResponse(JToken folderJson, JObject rootFolder)
        {
            // Copy top-level properties from the original response (formats, etc.)
            var wrappedResponse = new JObject();
            if (folderJson is JObject originalObj)
            {
                CopyProperties(originalObj, wrappedResponse,
                    prop => prop.Name != JSON_PROP_CHILDREN);
            }

            // Wrap the root folder in a children array (the structure expected by InitializeFolder)
            wrappedResponse[JSON_PROP_CHILDREN] = new JArray { rootFolder };
            
            return wrappedResponse;
        }

        /// <summary>
        /// Propagates properties (especially effectivePermissions) from a source folder to all folders
        /// in the tree path from root to leaf. Traverses down from root to leaf, copying properties
        /// to each folder along the path.
        /// This ensures all synthetic folders created by BuildFolderTree have the required permission properties.
        /// </summary>
        private static void PropagatePropertiesToAllFolders(JObject rootFolder, JObject leafFolder, JObject sourceFolder)
        {
            // Traverse from root down to leaf, copying properties to each folder along the path
            var targetPath = (string)leafFolder[JSON_PROP_PATH];
            var rootPath = (string)rootFolder[JSON_PROP_PATH];
            if (targetPath == null || rootPath == null)
                return; // Should not happen, but to be safe and avoid ReShaper warnings

            // Split paths into segments (filter out empty segments from leading/trailing slashes)
            var targetSegments = targetPath.Split('/').Where(s => !string.IsNullOrEmpty(s)).ToList();
            var rootSegments = rootPath.Split('/').Where(s => !string.IsNullOrEmpty(s)).ToList();
            
            // Get segments from root to leaf (skip root segments since we start there)
            var pathSegments = targetSegments.Skip(rootSegments.Count).ToList();
            
            // Start from root folder - copy properties to it
            CopyProperties(sourceFolder, rootFolder,
                prop => DO_NOT_COPY_PROPERTIES.All(p => prop.Name != p));
            
            // Traverse down from root to leaf, copying properties to each folder
            var currentFolder = rootFolder;
            foreach (var segment in pathSegments)
            {
                // Move to next folder in path (find child with matching name)
                if (currentFolder[JSON_PROP_CHILDREN] is JArray children)
                {
                    var nextFolder = children.FirstOrDefault(child => 
                        child is JObject childObj && 
                        (string)childObj[JSON_PROP_NAME] == segment) as JObject;
                    
                    if (nextFolder != null)
                    {
                        // Copy properties to this folder
                        CopyProperties(sourceFolder, nextFolder,
                            prop => DO_NOT_COPY_PROPERTIES.All(p => prop.Name != p));
                        
                        currentFolder = nextFolder;
                    }
                    else
                    {
                        // Should not happen - we built the tree with all segments
                        break;
                    }
                }
                else
                {
                    break;
                }
            }
        }
        
        private static void CopyProperties(JObject sourceObj, JObject destinationObj, Func<JProperty, bool> includeProp)
        {
            foreach (var property in sourceObj.Properties())
            {
                if (includeProp(property))
                {
                    destinationObj[property.Name] = property.Value.DeepClone();
                }
            }
        }
    }
}
