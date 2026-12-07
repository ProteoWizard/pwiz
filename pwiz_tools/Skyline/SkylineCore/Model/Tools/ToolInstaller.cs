/*
 * Original author: Daniel Broudy <daniel.broudy .at. gmail.com>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2013 University of Washington - Seattle, WA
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
using System.IO;
using System.Linq;
using System.Xml.Serialization;
using Ionic.Zip;
using Kajabity.Tools.Java;
using pwiz.Common.DataBinding;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.Databinding;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Util;
using pwiz.Skyline.Util.Extensions;

namespace pwiz.Skyline.Model.Tools
{
    /// <summary>
    /// Class for reading .properties files that describe external tools. 
    /// </summary>
    public class ExternalToolProperties
    {
        /// <summary>
        /// Constants for key values in a .properties file that describe a tool.
        /// </summary>
        public static class PropertiesConstants
        {
            // ReSharper disable LocalizableElement
            //Required
            public const string TITLE = "Title";                                        
            public const string COMMAND = "Command";                                    
            // Optional
            public const string ARGUMENTS = "Arguments";                                
            public const string INITIAL_DIRECTORY = "InitialDirectory";                 
            public const string OUTPUT_TO_IMMEDIATE_WINDOW = "OutputToImmediateWindow"; 
            public const string INPUT_REPORT_NAME = "InputReportName";                  
            public const string REPORT_SKYR_FILE = "ReportSkyrFile";                    
            public const string ARGS_COLLECTOR_DLL = "ArgsCollectorDll";                
            public const string ARGS_COLLECTOR_TYPE = "ArgsCollectorType";              
            public const string PACKAGE = "Package{0}";                                 
            public const string PACKAGE_VERSION = "Package{0}Version";                  
            public const string ANNOTATION = "Annotation{0}";                           
            //Package attributes in info.properties
            public const string NAME = "Name";                                          
            public const string VERSION = "Version";                                    
            public const string AUTHOR = "Author";                                      
            public const string DESCRIPTION = "Description";                            
            public const string PROVIDER = "Provider";                                  
            public const string IDENTIFIER = "Identifier";
            // ReSharper restore LocalizableElement

            // Defaults for optional values in the .properties file
            public static readonly Hashtable DEFAULTS = new Hashtable
                {
                    {ARGUMENTS, string.Empty},
                    {INITIAL_DIRECTORY, string.Empty},
                    {OUTPUT_TO_IMMEDIATE_WINDOW, string.Empty},
                    {INPUT_REPORT_NAME, string.Empty},
                    {REPORT_SKYR_FILE, string.Empty},
                    {ARGS_COLLECTOR_DLL, string.Empty},
                    {ARGS_COLLECTOR_TYPE, string.Empty},
                    {NAME, string.Empty},
                    {VERSION, string.Empty},
                    {AUTHOR, string.Empty},
                    {DESCRIPTION, string.Empty},
                    {PROVIDER, string.Empty},
                    {IDENTIFIER, string.Empty}
                };
        }

        private readonly JavaProperties _properties;

        public ExternalToolProperties(string filePath)
        {
            using (var fileStream = new FileStream(filePath, FileMode.Open))
            {
                _properties = new JavaProperties(PropertiesConstants.DEFAULTS);
                _properties.Load(fileStream);
            }
        }

        public ExternalToolProperties(FileStream fileStream)
        {
            _properties = new JavaProperties(PropertiesConstants.DEFAULTS);
            _properties.Load(fileStream);
        }

        public void Load(FileStream fileStream)
        {
            _properties.Clear();
            _properties.Load(fileStream);
        }

        public string lookup(string key)
        {
            return _properties.GetProperty(key);
        }

        #region Tool Attribut Accessors
        public string Title
        {
            get {return _properties.GetProperty(PropertiesConstants.TITLE) != null ? _properties.GetProperty(PropertiesConstants.TITLE).Trim() : null;}
        }
        public string Command
        {
            get {return _properties.GetProperty(PropertiesConstants.COMMAND) != null ? _properties.GetProperty(PropertiesConstants.COMMAND).Trim() : null;}
        }
        public string Arguments
        {
            get { return _properties.GetProperty(PropertiesConstants.ARGUMENTS); }
        }
        public string Initial_Directory
        {
            get { return _properties.GetProperty(PropertiesConstants.INITIAL_DIRECTORY); }
        }
        public string Output_to_Immediate_Window
        {
            get { return _properties.GetProperty(PropertiesConstants.OUTPUT_TO_IMMEDIATE_WINDOW); }
        }
        public string Input_Report_Name
        {
            get {return _properties.GetProperty(PropertiesConstants.INPUT_REPORT_NAME) != null ? _properties.GetProperty(PropertiesConstants.INPUT_REPORT_NAME).Trim() : null;}            
        }
        public string Report_Skyr_File
        {
            get { return _properties.GetProperty(PropertiesConstants.REPORT_SKYR_FILE); }
        }
        public string Args_Collector_Dll
        {
            get { return _properties.GetProperty(PropertiesConstants.ARGS_COLLECTOR_DLL); }
        }
        public string Args_Collector_Type
        {
            get { return _properties.GetProperty(PropertiesConstants.ARGS_COLLECTOR_TYPE); }
        }
        public string Description
        {
            get { return _properties.GetProperty(PropertiesConstants.DESCRIPTION); }
        }
        public string GetPackageName(int p)
        {
            string lookup = string.Format(PropertiesConstants.PACKAGE, p);
            string package = _properties.GetProperty(lookup);
            return package != null ? package.Trim() : null;
        }
        public string GetPackageVersion(int p)
        {
            string lookup = string.Format(PropertiesConstants.PACKAGE_VERSION, p);
            string packageVersion = _properties.GetProperty(lookup);
            return packageVersion != null ? packageVersion.Trim() : null;
        }
        public ToolPackage GetPackageWithVersion(int p)
        {
            string name = GetPackageName(p);
            if (name == null)
            {
                return null;
            }
            string version = GetPackageVersion(p);
            return new ToolPackage{Name = name, Version = version};
        }
        public string Name
        {
            get { return _properties.GetProperty(PropertiesConstants.NAME); }
        }
        public string Version
        {
            get
            {
                string version = _properties.GetProperty(PropertiesConstants.VERSION);
                //Check to see if the provided version is valid, if not return string.Empty
                return System.Version.TryParse(version, out _) ? version : string.Empty;
            }
        }
        public string Identifier
        {
            get { return _properties.GetProperty(PropertiesConstants.IDENTIFIER); }
        }
        public string Author
        {
            get { return _properties.GetProperty(PropertiesConstants.AUTHOR); }
        }
        public string Provider
        {
            get { return _properties.GetProperty(PropertiesConstants.PROVIDER); }
        }
        public string GetAnnotation(int a)
        {
            string lookup = string.Format(PropertiesConstants.ANNOTATION, a);
            string annotation = _properties.GetProperty(lookup);
            return annotation != null ? annotation.Trim() : null;
        }

        #endregion //Accessors
    }
    /// <summary>
    /// ShouldOverwrite - Function that when given a list of tools and a list of reports that would be removed by an installation
    ///  it returns a bool, true for overwrite, false for in parallel and null for cancel installation.
    /// InstallProgram - Function that finds a program path given a program path container.
    /// </summary>
    public interface IUnpackZipToolSupport
    {
        bool? ShouldOverwriteAnnotations(List<AnnotationDef> annotations);
        bool? ShouldOverwrite(string toolCollectionName,
                              string toolCollectionVersion,
                              List<ReportOrViewSpec> reportList,
                              string foundVersion,
                              string newCollectionName);

        string InstallProgram(ProgramPathContainer ppc, ICollection<ToolPackage> packages, string pathToInstallScript);
    }
    
    public static class ToolInstaller
    {
        public const string TOOL_INF = "tool-inf";
        public const string INFO_PROPERTIES = "info.properties";
        private const string INSTALL_R_PACKAGES = "InstallPackages.r";

        /// <summary>
        /// Function for unpacking zipped External tools.
        /// </summary>
        /// <param name="pathToZip">Path to the zipped file that contains the tool and all its assicaited files.</param>        
        /// <param name="unpackSupport"> Interface that implements required functions that are dependent on context.</param>
        /// <returns></returns>
        public static UnzipToolReturnAccumulator UnpackZipTool(string pathToZip, IUnpackZipToolSupport unpackSupport)
        {
            if (!Directory.Exists(pathToZip) && !File.Exists(pathToZip))
                throw new FileNotFoundException(pathToZip);

            //Removes any old folders that dont have Tools associated with them
            CheckToolDirConsistency();

            var retval = new UnzipToolReturnAccumulator();
            string name = Path.GetFileNameWithoutExtension(pathToZip);
            if (name == null)
            {                
                throw new ToolExecutionException(ToolsResources.ConfigureToolsDlg_unpackZipTool_Invalid_file_selected__No_tools_added_);
            }
            // This helps with zipfiles that have spaces in the titles. 
            // Consider: We may want to add quotes around usages of the $(ToolDir) macro incase the Tool directory has spaces in one of its directory names.
            name = name.Replace(' ', '_'); 

            string outerToolsFolderPath = ToolDescriptionHelpers.GetToolsDirectory();
            if (string.IsNullOrEmpty(outerToolsFolderPath))
            {
                throw new ToolExecutionException(ToolsResources.ConfigureToolsDlg_unpackZipTool_Error_unpacking_zipped_tools);
            }
            string tempFolderPath = Path.Combine(outerToolsFolderPath, @"Temp");

            var toolDir = new DirectoryInfo(tempFolderPath);
            if (!toolDir.Exists)
                toolDir.Create();

            // This naming conflict shouldn't happen. The temp file should be empty.
            // Consider: Try to delete the existing directory in the temp directory.
            string tempToolPath = Path.Combine(tempFolderPath, name);
            if (Directory.Exists(tempToolPath))
                tempToolPath = DirectoryEx.GetUniqueName(tempToolPath);

            using (new TemporaryDirectory(tempToolPath))
            {
                if (Directory.Exists(pathToZip))
                {
                    DirectoryCopy(pathToZip, tempToolPath);
                }
                else using (var zipFile = new ZipFile(pathToZip))
                {
                    try
                    {
                        zipFile.ExtractAll(tempToolPath, ExtractExistingFileAction.OverwriteSilently);
                    }
                    catch (Exception ex)
                    {
                        throw new ToolExecutionException(ToolsResources.ConfigureToolsDlg_unpackZipTool_Error_unpacking_zipped_tools, ex);
                    }
                }

                var dirInfo = new DirectoryInfo(tempToolPath);
                if (!dirInfo.Exists)
                    // Case where they try to load tools from an empty zipfile then the folder is never created.
                    dirInfo.Create();

                var toolInfDir = new DirectoryInfo(Path.Combine(tempToolPath, TOOL_INF));
                if (!toolInfDir.Exists)
                {
                    throw new ToolExecutionException(TextUtil.LineSeparate(
                            ToolsResources.ToolInstaller_UnpackZipTool_The_selected_zip_file_is_not_an_installable_tool_,
                            string.Format(ToolsResources.ToolInstaller_UnpackZipTool_Error__It_does_not_contain_the_required__0__directory_, TOOL_INF)));
                }

                var skylineVersion = GetSkylineVersion();
                var manifest = ReadManifest(toolInfDir, retval);
                var toolInfo = new ToolInfo(manifest);
                if (!manifest.AppliesTo(skylineVersion))
                {
                    throw new ToolExecutionException(string.Format(
                        ToolsResources.ToolInstaller_UnpackZipTool_The_tool__0__requires__1__version__2__or_later__This_is_version__3__,
                        toolInfo.PackageName, ProgramContext.Name, manifest.MinSkylineVersion, skylineVersion));
                }
                var platform = ToolManifestMenuItem.CurrentPlatform;
                if (!manifest.RunsOn(platform, skylineVersion))
                {
                    throw new ToolExecutionException(string.Format(
                        ToolsResources.ToolInstaller_UnpackZipTool_The_tool__0__does_not_run_on__1__,
                        toolInfo.PackageName, ToolManifestMenuItem.GetPlatformDisplayName(platform)));
                }

                // Reinstalling or updating a tool deletes the installed copy, which for a tool
                // installed for all users belongs to the owner of the installation folder.
                var toolsToBeOverwritten = GetToolsToBeOverwritten(toolInfo.PackageIdentifier);
                if (toolsToBeOverwritten.Any(tool => tool.IsReadOnly))
                {
                    throw new ToolExecutionException(string.Format(
                        ToolsResources.ToolInstaller_UnpackZipTool_The_tool__0__was_installed_for_all_users_of_this_Skyline_installation__Only_the_owner_of_the_installation_folder_can_reinstall_or_update_it_,
                        toolInfo.PackageName));
                }

                if (!HandleAnnotations(unpackSupport.ShouldOverwriteAnnotations,
                        GetToolInfFiles(toolInfDir, manifest.AnnotationFiles, toolInfo)))
                {
                    return null;
                }

                HandleLegacyQuaSAR(toolInfo);

                List<ReportOrViewSpec> newReports;
                var existingReports = FindReportConflicts(GetToolInfFiles(toolInfDir, manifest.ReportFiles, toolInfo),
                    out newReports);

                bool? overwrite = IsOverwrite(unpackSupport.ShouldOverwrite, toolsToBeOverwritten, existingReports, toolInfo);
                if (!overwrite.HasValue)
                {
                    // User canceled installation.
                    return null;
                }
                string DirectoryToRemove = null;
                if (overwrite.Value)
                {
                    // Delete the tools and their containing folder
                    if (toolsToBeOverwritten.Count > 0)
                    {
                        foreach (var tool in toolsToBeOverwritten)
                        {
                            Settings.Default.ToolList = Settings.Default.ToolList.ChangeRemove(tool);
                        }
                        // The tools are all guarenteed to be from the same directory by GetToolsToBeOverwritten
                        // and all toolDescriptions in a directory come from the same installation
                        DirectoryToRemove = toolsToBeOverwritten.First().ToolDirPath;
                    }

                    // Overwrite all existing reports. 
                    foreach (ReportOrViewSpec item in existingReports)
                    {
                        ReportSharing.SaveReport(PersistedViews.ExternalToolsGroup, item);
                    }
                }

                // Add all new reports.
                foreach (ReportOrViewSpec item in newReports)
                {
                    ReportSharing.SaveReport(PersistedViews.ExternalToolsGroup, item);
                }
                var reportRenameMapping = new Dictionary<string, string>();
                if (overwrite == false) // Dont overwrite so rename reports.
                {
                    // Deal with renaming reports!
                    foreach (ReportOrViewSpec item in existingReports)
                    {
                        string oldname = item.GetKey();
                        string newname = GetUniqueReportName(oldname);
                        reportRenameMapping.Add(oldname, newname);
                        ReportSharing.SaveReportAs(PersistedViews.ExternalToolsGroup, item, newname);
                    }
                }

                foreach (var menuItem in manifest.GetMenuItems(skylineVersion, platform))
                {
                    // We will replace the tool Directory value (null below) later when we know the import is sucessful.
                    AddTool(menuItem, manifest.Programs, retval, toolInfo, null, tempToolPath, reportRenameMapping);
                }
                foreach (var program in manifest.Programs.Where(p => p.InstallWithTool))
                {
                    AddProgram(retval, new ProgramPathContainer(program.Name, program.Version), program.Packages.ToList());
                }

                // Check if we need to install a program
                if (retval.Installations.Count > 0)
                {
                    foreach (var ppc in retval.Installations.Keys)
                    {
                        string pathToPackageInstallScript = null;
                        if (ppc.ProgramName.Equals(@"R") && retval.Installations[ppc].Count != 0)
                        {
                            string installScript = manifest.Programs.FirstOrDefault(program =>
                                Equals(new ProgramPathContainer(program.Name, program.Version), ppc))?.InstallScript ?? INSTALL_R_PACKAGES;
                            pathToPackageInstallScript = Path.Combine(tempToolPath, TOOL_INF, installScript);
                            if (!File.Exists(pathToPackageInstallScript))
                            {
                                throw new ToolExecutionException(TextUtil.LineSeparate(string.Format(ToolsResources.ToolInstaller_UnpackZipTool_Error__There_is_a_file_missing_the__0__zip, name),
                                                                        string.Empty,
                                                                        string.Format(ToolsResources.ToolInstaller_UnpackZipTool_Tool_Uses_R_and_specifies_Packages_without_an__0__file_in_the_tool_inf_directory_, installScript)));
                            }
                        }

                        string path = unpackSupport.InstallProgram(ppc, retval.Installations[ppc], pathToPackageInstallScript);
                        if (path == null)
                        {
                            // Cancel installation
                            return null;
                        }
                        else if (path != string.Empty)
                        {
                            if (Settings.Default.ToolFilePaths.ContainsKey(ppc))
                                Settings.Default.ToolFilePaths.Remove(ppc);
                            Settings.Default.ToolFilePaths.Add(ppc, path);
                        }
                    }
                }
                // We don't decide the final toolDirPath until we make it to here.
                // This will require some fixing of the tooldir and path to dll in each of the tools in retval.validtoolsfound
                // It also enables us to not delete the tools from the tool list unless we have a sucessful installation.

                // Decide the permToolPath.
                if (DirectoryToRemove != null)
                    DirectoryEx.SafeDelete(DirectoryToRemove);

                // Final Directory Location.
                string permToolPath = DirectoryEx.GetUniqueName(Path.Combine(outerToolsFolderPath, name));

                foreach (var tool in retval.ValidToolsFound)
                {
                    tool.ToolDirPath = permToolPath;
                    if (!string.IsNullOrEmpty(tool.ArgsCollectorDllPath))
                        tool.ArgsCollectorDllPath = Path.Combine(permToolPath, tool.ArgsCollectorDllPath);
                    Settings.Default.ToolList = Settings.Default.ToolList.ChangeAdd(tool);
                }

                if (retval.ValidToolsFound.Count != 0)
                {
                    TryHelper.TryTwice(() => Directory.Move(tempToolPath, permToolPath),
                        $@"Directory.Move({tempToolPath}, {permToolPath})");
                }
                else if (retval.MessagesThrown.Count == 0)
                {
                    retval.MessagesThrown.Add(ToolsResources.ToolInstaller_UnpackZipTool_The_selected_zip_file_did_not_specify_any_items_to_add_to_the_Tools_menu_);
                }
            }
            return retval;
        }

        private static void DirectoryCopy(string sourceDirName, string destDirName)
        {
            // Get the subdirectories for the specified directory.
            DirectoryInfo dir = new DirectoryInfo(sourceDirName);
            DirectoryInfo[] dirs = dir.GetDirectories();

            // If the destination directory doesn't exist, create it. 
            if (!Directory.Exists(destDirName))
            {
                Directory.CreateDirectory(destDirName);
            }

            // Get the files in the directory and copy them to the new location.
            FileInfo[] files = dir.GetFiles();
            foreach (FileInfo file in files)
            {
                string temppath = Path.Combine(destDirName, file.Name);
                file.CopyTo(temppath, false);
            }

            foreach (DirectoryInfo subdir in dirs)
            {
                string temppath = Path.Combine(destDirName, subdir.Name);
                DirectoryCopy(subdir.FullName, temppath);
            }
        }

        /// <summary>
        /// Removes any old folders in the ToolDir that dont have tools associated with them
        /// For the case where we have used a dll and couldn't delete it in some past instance of Skyline.
        /// </summary>
        public static void CheckToolDirConsistency()
        {
            var referencedPaths = Settings.Default.ToolList.Where(t => !string.IsNullOrEmpty(t.ToolDirPath))
                                              .Select(t => t.ToolDirPath).ToArray();
            string toolsDir = ToolDescriptionHelpers.GetToolsDirectory();
            if (string.IsNullOrEmpty(toolsDir) || !Directory.Exists(toolsDir))
                return;
            foreach (var folder in Directory.EnumerateDirectories(toolsDir))
            {
                if (!referencedPaths.Contains(folder))
                {
                    DirectoryEx.SafeDelete(folder);
                }
            }
        }

        /// <summary>
        /// The version of this Skyline, or the highest possible version when it cannot be read,
        /// since a build that cannot report its version is not older than this code.
        /// </summary>
        public static Version GetSkylineVersion()
        {
            return Version.TryParse(Install.BareVersion, out var version) ? version : new Version(int.MaxValue, int.MaxValue);
        }

        private class ToolInfo
        {
            public ToolInfo(ToolManifest manifest)
            {
                PackageVersion = manifest.Version;
                PackageName = manifest.Name.Text;
                PackageIdentifier = manifest.Identifier;
            }

            public string PackageVersion { get; }
            public string PackageName { get; }
            public string PackageIdentifier { get; }
        }

        /// <summary>
        /// Reads tool-inf/tool.json if the tool has one, and otherwise the .properties files that
        /// older versions of Skyline read, turned into the same <see cref="ToolManifest"/>.
        /// </summary>
        private static ToolManifest ReadManifest(DirectoryInfo toolInfDir, UnzipToolReturnAccumulator accumulator)
        {
            string manifestFile = Path.Combine(toolInfDir.FullName, ToolManifest.FILE_NAME);
            return File.Exists(manifestFile)
                ? ReadJsonManifest(manifestFile, accumulator)
                : ReadPropertiesManifest(toolInfDir, accumulator);
        }

        private static ToolManifest ReadJsonManifest(string manifestFile, UnzipToolReturnAccumulator accumulator)
        {
            ToolManifest manifest;
            try
            {
                manifest = ToolManifest.Deserialize(File.ReadAllText(manifestFile));
            }
            catch (Exception exception)
            {
                throw new ToolExecutionException(TextUtil.LineSeparate(
                    string.Format(ToolsResources.ToolInstaller_GetToolInfo_Failed_to_process_the__0__file, ToolManifest.FILE_NAME),
                    exception.Message), exception);
            }
            if (manifest == null)
            {
                throw new ToolExecutionException(string.Format(ToolsResources.ToolInstaller_GetToolInfo_Failed_to_process_the__0__file, ToolManifest.FILE_NAME));
            }
            // ReSharper disable LocalizableElement
            CheckNonEmptyValue(manifest.Identifier, ToolManifest.FILE_NAME, "identifier");
            CheckNonEmptyValue(manifest.Version, ToolManifest.FILE_NAME, "version");
            CheckNonEmptyValue(manifest.Name?.Text, ToolManifest.FILE_NAME, "name");
            // ReSharper restore LocalizableElement
            var validMenuItems = new List<ToolManifestMenuItem>();
            foreach (var menuItem in manifest.MenuItems)
            {
                if (string.IsNullOrWhiteSpace(menuItem.Title?.Text) || string.IsNullOrWhiteSpace(menuItem.Command))
                    accumulator.AddMessage(GetMissingTitleOrCommandMessage(ToolManifest.FILE_NAME));
                else
                    validMenuItems.Add(menuItem);
            }
            manifest.MenuItems = validMenuItems;
            return manifest;
        }

        private static ToolManifest ReadPropertiesManifest(DirectoryInfo toolInfDir, UnzipToolReturnAccumulator accumulator)
        {
            string infoFile = Path.Combine(toolInfDir.FullName, INFO_PROPERTIES);
            if (!File.Exists(infoFile))
            {
                throw new ToolExecutionException(TextUtil.LineSeparate(
                    Resources.ToolInstaller_UnpackZipTool_The_selected_zip_file_is_not_a_valid_installable_tool_,
                    string.Format(ToolsResources.ToolInstaller_GetToolInfo_Error__It_does_not_contain_the_required__0__in_the__1__directory_,
                                  INFO_PROPERTIES, TOOL_INF)));
            }
            ExternalToolProperties info;
            try
            {
                info = new ExternalToolProperties(infoFile);
            }
            catch (Exception)
            {
                throw new ToolExecutionException(string.Format(ToolsResources.ToolInstaller_GetToolInfo_Failed_to_process_the__0__file, INFO_PROPERTIES));
            }

            var manifest = new ToolManifest
            {
                Version = CheckNonEmptyValue(info.Version, INFO_PROPERTIES, ExternalToolProperties.PropertiesConstants.VERSION),
                Identifier = CheckNonEmptyValue(info.Identifier, INFO_PROPERTIES, ExternalToolProperties.PropertiesConstants.IDENTIFIER),
                Name = new LocalizedText(CheckNonEmptyValue(info.Name, INFO_PROPERTIES, ExternalToolProperties.PropertiesConstants.NAME))
            };
            var infoProgram = AddPropertiesPackages(manifest, info);
            if (infoProgram != null)
                infoProgram.InstallWithTool = true;

            // Need to filter for .sky files only, as .GetFiles(".sky") also returns .skyr files
            var skyFiles = toolInfDir.GetFiles().Where(file => file.Extension.Equals(SrmDocument.EXT))
                .Select(file => file.Name).ToList();
            var skyrFiles = toolInfDir.GetFiles(@"*" + ReportSpecList.EXT_REPORTS).Select(file => file.Name).ToList();
            manifest.AnnotationFiles = skyFiles;
            manifest.ReportFiles = skyrFiles.Count > 0 ? skyrFiles : skyFiles;

            foreach (FileInfo file in toolInfDir.GetFiles(@"*.properties"))
            {
                if (file.Name == INFO_PROPERTIES)
                    continue;
                ExternalToolProperties readin;
                try
                {
                    readin = new ExternalToolProperties(file.FullName);
                }
                catch (Exception)
                {
                    accumulator.AddMessage(string.Format(ToolsResources.ConfigureToolsDlg_unpackZipTool_Failed_to_process_file_0_The_tool_described_failed_to_import,
                                                         file.Name));
                    continue;
                }
                if (readin.Title == null || readin.Command == null)
                {
                    accumulator.AddMessage(GetMissingTitleOrCommandMessage(file.Name));
                    continue;
                }
                AddPropertiesPackages(manifest, readin);
                var menuItem = new ToolManifestMenuItem
                {
                    Title = new LocalizedText(readin.Title),
                    Command = readin.Command,
                    Arguments = readin.Arguments,
                    InitialDirectory = readin.Initial_Directory,
                    OutputToImmediateWindow = readin.Output_to_Immediate_Window.Contains(@"True"),
                    InputReport = readin.Input_Report_Name,
                    ArgsCollectorDll = readin.Args_Collector_Dll,
                    ArgsCollectorType = readin.Args_Collector_Type
                };
                for (int i = 1; ; i++)
                {
                    string annotation = readin.GetAnnotation(i);
                    if (string.IsNullOrEmpty(annotation))
                        break;
                    menuItem.Annotations.Add(annotation);
                }
                manifest.MenuItems.Add(menuItem);
            }
            return manifest;
        }

        /// <summary>
        /// Adds the Package1, Package1Version, ... of a .properties file whose Command is a
        /// $(ProgramPath(...)) macro to the manifest's program for that macro, and returns that
        /// program, or null when the Command is not such a macro.
        /// </summary>
        private static ToolManifestProgram AddPropertiesPackages(ToolManifest manifest, ExternalToolProperties readin)
        {
            var ppc = ToolMacros.GetProgramPathContainer(readin.Command);
            if (ppc == null)
                return null;
            var program = manifest.Programs.FirstOrDefault(p =>
                Equals(new ProgramPathContainer(p.Name, p.Version), ppc));
            if (program == null)
            {
                program = new ToolManifestProgram { Name = ppc.ProgramName, Version = ppc.ProgramVersion };
                manifest.Programs.Add(program);
            }
            for (int i = 1; ; i++)
            {
                var package = readin.GetPackageWithVersion(i);
                if (package == null)
                    break;
                program.Packages.Add(package);
            }
            return program;
        }

        private static string CheckNonEmptyValue(string value, string fileName, string attributeName)
        {
            if (string.IsNullOrEmpty(value))
            {
                throw new ToolExecutionException(TextUtil.LineSeparate(
                    Resources.ToolInstaller_UnpackZipTool_The_selected_zip_file_is_not_a_valid_installable_tool_,
                    string.Format(Resources.ToolInstaller_UnpackZipTool_Error__The__0__does_not_contain_a_valid__1__attribute_,
                                  fileName, attributeName)));
            }
            return value;
        }

        private static string GetMissingTitleOrCommandMessage(string fileName)
        {
            return string.Format(TextUtil.LineSeparate(
                Resources.ConfigureToolsDlg_unpackZipTool_Invalid_Tool_Description_in_file__0__,
                Resources.ConfigureToolsDlg_unpackZipTool_Title_and_Command_are_required,
                Resources.ConfigureToolsDlg_unpackZipTool_skipping_that_tool_), fileName);
        }

        /// <summary>
        /// The files in tool-inf with the given names, which must all exist.
        /// </summary>
        private static IList<FileInfo> GetToolInfFiles(DirectoryInfo toolInfDir, IEnumerable<string> fileNames, ToolInfo toolInfo)
        {
            var files = new List<FileInfo>();
            foreach (var fileName in fileNames)
            {
                var file = new FileInfo(Path.Combine(toolInfDir.FullName, fileName));
                if (!file.Exists)
                {
                    throw new ToolExecutionException(string.Format(ToolsResources.ToolInstaller_AddToolFromProperties_Missing_the_file__0___Tool__1__import_failed,
                        Path.Combine(TOOL_INF, fileName), toolInfo.PackageName));
                }
                files.Add(file);
            }
            return files;
        }

        private static bool HandleAnnotations(Func<List<AnnotationDef>, bool?> shouldOverwriteAnnotations, IEnumerable<FileInfo> skyFiles)
        {
            var srmSerialzer = new XmlSerializer(typeof(SrmDocument));
            var conflictAnnotations = new List<AnnotationDef>();
            var newAnnotations = new List<AnnotationDef>();
            foreach (FileInfo file in skyFiles)
            {
                SrmDocument document;
                try
                {
                    using (var stream = File.OpenRead(file.FullName))
                    {
                        document = (SrmDocument)srmSerialzer.Deserialize(stream);
                    }
                }
                catch (Exception exception)
                {
                    throw new IOException(string.Format(Resources.SerializableSettingsList_ImportFile_Failure_loading__0__,
                                                        file.FullName), exception);
                }

                foreach (AnnotationDef annotationDef in document.Settings.DataSettings.AnnotationDefs)
                {
                    AnnotationDef existingAnnotation;
                    if (!Settings.Default.AnnotationDefList.TryGetValue(annotationDef.GetKey(), out existingAnnotation))
                    {
                        newAnnotations.Add(annotationDef);
                    }
                    else if (!ToolDescription.EquivalentAnnotations(existingAnnotation, annotationDef))
                    {
                        conflictAnnotations.Add(annotationDef);
                    }
                }
            }

            bool? overwriteAnnotations = conflictAnnotations.Count != 0
                                             ? shouldOverwriteAnnotations(conflictAnnotations)
                                             : false;

            if (!overwriteAnnotations.HasValue)
            {
                // Cancelled by user
                return false;
            }

            if (overwriteAnnotations == true)
            {
                newAnnotations.AddRange(conflictAnnotations);
            }

            foreach (AnnotationDef annotation in newAnnotations)
            {
                Settings.Default.AnnotationDefList = Settings.Default.AnnotationDefList.ChangeValue(annotation);
            }
            return true;
        }

        private static void HandleLegacyQuaSAR(ToolInfo info)
        {
            if (info.PackageIdentifier.Equals(@"URN:LSID:carr.broadinstitute.org:quasar"))
            {
                var deprecatedQuaSAR = Settings.Default.ToolList.FirstOrDefault(toolDesc =>
                   toolDesc.Title.Equals(ToolList.DEPRECATED_QUASAR.Title) &&
                   toolDesc.Command.Equals(ToolList.DEPRECATED_QUASAR.Command));
                if (deprecatedQuaSAR != null)
                {
                    Settings.Default.ToolList = Settings.Default.ToolList.ChangeRemove(deprecatedQuaSAR);
                    Settings.Default.PersistedViews.RemoveView(PersistedViews.ExternalToolsGroup.Id, ReportSpecList.QUASAR_REPORT_NAME);
                }
            }
        }

        private static List<ToolDescription> GetToolsToBeOverwritten(string packageIdentifier)
        {
            List<ToolDescription> toolsToBeOverwritten = new List<ToolDescription>(
                Settings.Default.ToolList.Where((tool => tool.PackageIdentifier == packageIdentifier)));

            var mostRecent = FindMostRecentVersion(toolsToBeOverwritten);
            if (mostRecent != null)
            {
                string version = mostRecent.PackageVersion;
                toolsToBeOverwritten = toolsToBeOverwritten.Where(t => Equals(t.PackageVersion, version)).ToList();
            }

            if (toolsToBeOverwritten.Count > 0)
            {
                // Filter toolsToBeOverWritten so that they are all from the same toolDir.
                string overwritePath = toolsToBeOverwritten.First().ToolDirPath;
                toolsToBeOverwritten = toolsToBeOverwritten.Where(t => Equals(t.ToolDirPath, overwritePath)).ToList();
            }
            return toolsToBeOverwritten;
        }

        private static string GetPermToolPath(string basePath,
                                             IList<ToolDescription> toolsToBeOverwritten)
        {
            for (int i = 0; ; i++)
            {
                // First try with no number appended, then try with appended numbers searching for a reasonable folder name that
                // corresponds with the name of the .zip file that only contains tools with the same unique identifier (or no tools)
                string permToolPath = basePath;
                if (i > 0)
                    permToolPath += i;

                var toolsUsingDir = new List<ToolDescription>();
                if (Directory.Exists(permToolPath))
                    toolsUsingDir.AddRange(Settings.Default.ToolList.Where(tool => tool.ToolDirPath == permToolPath));

                if (toolsUsingDir.All(toolsToBeOverwritten.Contains))
                    return permToolPath;
            }
        }


        /// <summary>
        /// Reads the reports in .skyr files, and in .sky documents.
        /// </summary>
        private static List<ReportOrViewSpec> GetReportsFromFiles(IEnumerable<FileInfo> reportFiles)
        {
            var srmSerialzer = new XmlSerializer(typeof(SrmDocument));
            var loadedItems = new List<ReportOrViewSpec>();
            foreach (FileInfo file in reportFiles)
            {
                if (!file.Extension.Equals(SrmDocument.EXT))
                {
                    try
                    {
                        using (var stream = File.OpenRead(file.FullName))
                        {
                            loadedItems.AddRange(ReportSharing.DeserializeReportList(stream));
                        }
                    }
                    catch (Exception exception)
                    {
                        throw new IOException(
                            string.Format(Resources.SerializableSettingsList_ImportFile_Failure_loading__0__,
                                file.FullName), exception);
                    }
                }
                else
                {
                    SrmDocument document;
                    try
                    {
                        using (var stream = File.OpenRead(file.FullName))
                        {
                            document = (SrmDocument) srmSerialzer.Deserialize(stream);
                        }
                    }
                    catch (Exception exception)
                    {
                        throw new IOException(string.Format(
                            Resources.SerializableSettingsList_ImportFile_Failure_loading__0__,
                            file.FullName), exception);
                    }

                    var reports = document.Settings.DataSettings.ViewSpecList.ViewSpecLayouts;
                    foreach (ViewSpecLayout report in reports)
                    {
                        loadedItems.Add(new ReportOrViewSpec(report));
                    }
                }
            }

            return loadedItems;
        }


        /// <summary>
        /// Generate the list of Existing Reports that would be modified and the list of new reports
        /// </summary>
        private static List<ReportOrViewSpec> FindReportConflicts(IEnumerable<FileInfo> reportFiles, out List<ReportOrViewSpec> newReports)
        {
            var existingReports = new List<ReportOrViewSpec>();
            newReports = new List<ReportOrViewSpec>();

            var externalToolReports =
                Settings.Default.PersistedViews.GetViewSpecList(PersistedViews.ExternalToolsGroup.Id);
            Dictionary<string, ViewSpecLayout> allExistingReports = new Dictionary<string, ViewSpecLayout>();
            if (externalToolReports != null)
            {
                foreach (var viewSpec in externalToolReports.ViewSpecLayouts)
                {
                    allExistingReports[viewSpec.Name] = viewSpec;
                }
            }

            var loadedItems = GetReportsFromFiles(reportFiles);
                
                
            foreach (var reportOrViewSpec in loadedItems)
            {
                ViewSpecLayout existingView;
                if (allExistingReports.TryGetValue(reportOrViewSpec.GetKey(), out existingView))
                {
                    if (!ReportSharing.AreEquivalent(reportOrViewSpec, new ReportOrViewSpec(existingView)))
                    {
                        existingReports.Add(reportOrViewSpec);
                    }
                    else
                    {
                        newReports.Add(reportOrViewSpec);
                    }
                }
                else
                {
                    newReports.Add(reportOrViewSpec);
                }
            }
                // We now have the list of Reports that would have a naming conflict. 
            return existingReports;
        }

        private delegate bool? ShouldOverwrite(string toolCollectionName,
                              string toolCollectionVersion,
                              List<ReportOrViewSpec> reportList,
                              string foundVersion,
                              string newCollectionName);

        private static bool? IsOverwrite(ShouldOverwrite shouldOverwrite,
                                        List<ToolDescription> toolsToBeOverwritten,
                                        List<ReportOrViewSpec> existingReports,
                                        ToolInfo toolInfo)
        {
            if (toolsToBeOverwritten.Count > 0)
            {
                // There is one weird case where the toolsToBeOverwritten could come from differnt packageNames.
                //     We have already ensured they all have the same version number and same unique identifier. If there 
                //     are different package names then they have installed incorrectly defined tools
                var tool = toolsToBeOverwritten.First();
                string toolCollectionName = tool.PackageName + @" v" + tool.PackageVersion;
                string toolCollectionVersion = tool.PackageVersion;

                return shouldOverwrite(toolCollectionName, toolCollectionVersion, existingReports,
                                            toolInfo.PackageVersion, toolInfo.PackageName);
            }
            else if (existingReports.Count > 0)
            {
                return shouldOverwrite(null, null, existingReports, toolInfo.PackageVersion, toolInfo.PackageName);
            }
            // No conflicts
            return true;
        }

        private static void AddTool(ToolManifestMenuItem menuItem,
                                    IList<ToolManifestProgram> programs,
                                    UnzipToolReturnAccumulator accumulator,
                                    ToolInfo toolInfo,
                                    string placeHolderToolPath,
                                    string tempToolPath,
                                    IDictionary<string, string> reportRenameMapping)
        {
            string title = menuItem.Title.Text.Trim();
            string command = ProcessCommand(menuItem.Command, title, programs, tempToolPath, accumulator);
            if (string.IsNullOrEmpty(command))
                return;

            string reportTitle = menuItem.InputReport?.Trim();
            List<AnnotationDef> annotations = new List<AnnotationDef>();
            // Check we have the relevant report
            if (!string.IsNullOrWhiteSpace(reportTitle))
            {
                if (reportRenameMapping.TryGetValue(reportTitle, out var value))
                {
                    //Apply report renaming if install in parallel was selectedd
                    reportTitle = value;
                }
                // Check if they are still missing the report they want
                if (!ReportSharing.GetExistingReports().ContainsKey(PersistedViews.ExternalToolsGroup.Id.ViewName(reportTitle)))
                {
                    accumulator.AddMessage(string.Format(Resources.UnpackZipToolHelper_UnpackZipTool_The_tool___0___requires_report_type_titled___1___and_it_is_not_provided__Import_canceled_,
                                                         title, reportTitle));
                    return;
                }
                // Get annotations for this specific tool
                annotations.AddRange(menuItem.Annotations.Select(annotation => Settings.Default.AnnotationDefList[annotation]));
            }
            //Check the ArgsCollector Dll exists.
            string dllPath = menuItem.ArgsCollectorDll;
            if (!string.IsNullOrEmpty(dllPath))
            {
                // Handle case where they prepended the DllPath with $(ToolDir)\\.
                // ReSharper disable once LocalizableElement
                if (dllPath.StartsWith(ToolMacros.TOOL_DIR + "\\"))
                {
                    dllPath = dllPath.Substring(ToolMacros.TOOL_DIR.Length + 1);
                }
                if (!File.Exists(Path.Combine(tempToolPath, dllPath)))
                {
                    accumulator.AddMessage(string.Format(ToolsResources.ToolInstaller_AddToolFromProperties_Missing_the_file__0___Tool__1__import_failed, dllPath,
                                                         title));
                    return;
                }
                // Path to the dll gets renamed at the end of the UnpackZipTools Function when we
                // finally decide the directory for the $(ToolDir)
            }

            //Make sure tools get a unique title, with the same number added to its translations.
            string uniqueTitle = GetUniqueToolTitle(title);
            string uniqueSuffix = uniqueTitle.Substring(title.Length);
            Dictionary<string, string> titleTranslations = null;
            if (menuItem.Title.Translations.Count > 0)
            {
                titleTranslations = menuItem.Title.Translations.ToDictionary(translation => translation.Key,
                    translation => translation.Value.Trim() + uniqueSuffix, StringComparer.OrdinalIgnoreCase);
            }

            //Append each tool to the return value
            accumulator.AddTool(new ToolDescription(uniqueTitle,
                                               command,
                                               menuItem.Arguments,
                                               menuItem.InitialDirectory,
                                               menuItem.OutputToImmediateWindow,
                                               reportTitle,
                                               dllPath,
                                               menuItem.ArgsCollectorType ?? string.Empty,
                                               placeHolderToolPath,
                                               annotations,
                                               toolInfo.PackageVersion,
                                               toolInfo.PackageIdentifier,
                                               toolInfo.PackageName)
            {
                TitleTranslations = titleTranslations
            });
        }

        private static string ProcessCommand(string command, string title, IList<ToolManifestProgram> programs,
            string tempToolPath, UnzipToolReturnAccumulator accumulator)
        {
            command = command.Trim();
            var programPathContainer = ToolMacros.GetProgramPathContainer(command);
            if (!ToolDescription.IsWebPageCommand(command) && programPathContainer == null)
            {
                // ReSharper disable once LocalizableElement
                if (command.StartsWith(ToolMacros.TOOL_DIR + "\\"))
                {
                    command = command.Substring(ToolMacros.TOOL_DIR.Length + 1);
                }
                // Tool packages write their paths with backslashes, which are no separator on macOS and Linux
                command = command.Replace('\\', Path.DirectorySeparatorChar);
                if (!File.Exists(Path.Combine(tempToolPath, command)))
                {
                    accumulator.AddMessage(string.Format(ToolsResources.ToolInstaller_AddToolFromProperties_Missing_the_file__0___Tool__1__import_failed, command, title));
                    return null;
                }
                command = Path.Combine(ToolMacros.TOOL_DIR, command);
            }
            else if (programPathContainer != null) // If it is a ProgramPath macro
            {
                // Only a command that is installed asks for its program and that program's packages
                var program = programs.FirstOrDefault(p => Equals(new ProgramPathContainer(p.Name, p.Version), programPathContainer));
                AddProgram(accumulator, programPathContainer, program?.Packages.ToList() ?? new List<ToolPackage>());
            }
            return command;
        }

        /// <summary>
        /// Asks for a program to be found or installed, unless its path is already known and
        /// there are no packages to install in it.
        /// </summary>
        private static void AddProgram(UnzipToolReturnAccumulator accumulator,
                                       ProgramPathContainer programPathContainer, List<ToolPackage> packages)
        {
            if (!Settings.Default.ToolFilePaths.ContainsKey(programPathContainer) || packages.Count > 0)
                accumulator.AddInstallation(programPathContainer, packages);
        }

        private static ToolDescription FindMostRecentVersion(List<ToolDescription> toolsToBeOverwritten)
        {
            if (toolsToBeOverwritten.Count == 0)
                return null;
            ToolDescription newestTool = toolsToBeOverwritten.FirstOrDefault(t => !string.IsNullOrEmpty(t.PackageVersion));
            if (newestTool == null)
                return null;

            Version newestVersion = new Version(newestTool.PackageVersion);
            foreach (var tool in toolsToBeOverwritten)
            {
                if (!string.IsNullOrEmpty(tool.PackageVersion))
                {
                    Version v = new Version(tool.PackageVersion);
                    if (v > newestVersion)
                    {
                        newestVersion = v;
                        newestTool = tool;
                    }
                }
            }
            return newestTool;
        }

        public static string GetUniqueName(string name, Func<string, bool> isUnique)
        {
            // Not a format string, which a name with a brace in it would break
            for (int i = 1; ; i++)
            {
                string version = name + i;
                if (isUnique(version))
                {
                    return version;
                }
            }
        }

        public static string GetUniqueFormat(string formatString, Func<string, bool> isUnique)
        {
            for (int i = 1; ; i++)
            {
                string version = string.Format(formatString, i);
                if (isUnique(version))
                {
                    return version;
                }
            }
        }
        
        private static string GetUniqueToolTitle(string title)
        {
            return Settings.Default.ToolList.Any(item => item.Title == (title))
                       ? GetUniqueName(title, value => Settings.Default.ToolList.All(item => item.Title != (value)))
                       : title;
        }

        private static string GetUniqueReportName(string key)
        {
//            var existingReports = ReportSharing.GetExistingReports();
//            return existingReports.ContainsKey(key)
//                       ? GetUniqueName(key, value => !existingReports.ContainsKey(value))
//                       : key;
            return null;
        }

        public class UnzipToolReturnAccumulator
        {
            public List<ToolDescription> ValidToolsFound { get; private set; }
            public List<string> MessagesThrown { get; private set; }
            public Dictionary<ProgramPathContainer,List<ToolPackage>> 
                Installations { get; private set; }
            
            public UnzipToolReturnAccumulator()
            {
                ValidToolsFound = new List<ToolDescription>();
                MessagesThrown = new List<string>();
                Installations = new Dictionary<ProgramPathContainer, List<ToolPackage>>();
            }

            public void AddMessage(string s)
            {
                MessagesThrown.Add(s);
            }

            public void AddTool(ToolDescription t)
            {
                ValidToolsFound.Add(t);
            }

            public void AddInstallation(ProgramPathContainer ppc, List<ToolPackage> packages )
            {
                List<ToolPackage> listPackages;
                if (Installations.TryGetValue(ppc, out listPackages))
                {
                    listPackages.AddRange(packages.Where(p => !listPackages.Contains(p)));
                }
                else
                {
                    Installations.Add(ppc, packages);
                }
            }
        }
    }

    public class ToolPackage
    {
        public string Name { get; set; }
        public string Version { get; set; }
    }
}
