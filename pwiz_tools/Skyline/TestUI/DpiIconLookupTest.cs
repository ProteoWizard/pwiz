/*
 * Original author: Rita Chupalov <ritach .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Fable 5.1) <noreply .at. anthropic.com>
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
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Resources;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Common.Controls;
using pwiz.Skyline.Properties;
using pwiz.Skyline.UtilUI;
using pwiz.SkylineTestUtil;
using CommonResources = pwiz.Common.Properties.Resources;

namespace pwiz.SkylineTest
{
    /// <summary>
    /// DpiIcons.PrepareIcons finds the resource name of a designer image by its pixels, so
    /// every small Resources.resx bitmap of Skyline and of pwiz.Common must map back to its
    /// own name - or to a twin with identical pixels, listed here so a new ambiguity is
    /// caught when an icon is added.
    /// </summary>
    [TestClass]
    public class DpiIconLookupTest : AbstractUnitTest
    {
        private const int ICON_NATIVE_MAX = 16;

        // Pairs whose natives are pixel-identical: the lookup returns the ordinal-first name
        private static readonly Dictionary<string, string> PIXEL_TWINS = new Dictionary<string, string>
        {
            { @"PeakBlank", @"Blank" },
            { @"ReplicateMissing", @"FileMissing" }
        };

        private static readonly Dictionary<string, string> COMMON_PIXEL_TWINS = new Dictionary<string, string>
        {
            { @"PlainLayout", @"DataColumn" }
        };

        [TestMethod]
        public void TestDpiIconLookup()
        {
            CheckSkylineLookup();
            CheckCommonLookup();
        }

        private static void CheckSkylineLookup()
        {
            using (var save = ImageResources.Save)
                AssertEx.AreEqual(nameof(ImageResources.Save), DpiUtil.GetIconName(save));
            using (var statusButton = ImageResources.AllIonsStatusButton)   // 14 px native
                AssertEx.AreEqual(nameof(ImageResources.AllIonsStatusButton), DpiUtil.GetIconName(statusButton));
            using (var unknown = new Bitmap(ICON_NATIVE_MAX, ICON_NATIVE_MAX))
                AssertEx.IsNull(DpiUtil.GetIconName(unknown));
            using (var large = ImageResources.ProteoWizard)
                AssertEx.IsNull(DpiUtil.GetIconName(large));
            // A ToolStripItem makes its ImageTransparentColor transparent in the bitmap it is
            // given, which is how the designer's keyed natives arrive at PrepareIcons
            foreach (var key in new[] { Color.Magenta, Color.Fuchsia, Color.White, Color.Transparent })
            {
                using (var button = new ToolStripButton())
                {
                    button.ImageTransparentColor = key;
                    button.Image = ImageResources.Save;
                    AssertEx.AreEqual(nameof(ImageResources.Save), DpiUtil.GetIconName(button.Image, key), key.Name);
                }
            }

            var checkedIcons = CheckNativeLookup(typeof(ImageResources), ImageResources.ResourceManager, PIXEL_TWINS);
            AssertEx.IsTrue(checkedIcons > 100, $@"Expected the small icons of Resources.resx, found {checkedIcons}");
        }

        /// <summary>
        /// The Document Grid bar and the Edit Report dialog draw pwiz.Common's resources,
        /// which the loader indexes per assembly: a Common native resolves through its own
        /// Resources class and not through Skyline's.
        /// </summary>
        private static void CheckCommonLookup()
        {
            using (var pivot = CommonResources.Pivot)
            {
                AssertEx.AreEqual(nameof(CommonResources.Pivot), DpiIcons.GetIconName(typeof(CommonResources), pivot));
                AssertEx.IsNull(DpiUtil.GetIconName(pivot));
            }
            using (var save = ImageResources.Save)
                AssertEx.IsNull(DpiIcons.GetIconName(typeof(CommonResources), save));

            var checkedIcons = CheckNativeLookup(typeof(CommonResources), CommonResources.ResourceManager,
                COMMON_PIXEL_TWINS);
            AssertEx.IsTrue(checkedIcons > 25,
                $@"Expected the small icons of pwiz.Common's Resources.resx, found {checkedIcons}");
        }

        /// <summary>
        /// Every bitmap up to 16 px in the resource set resolves to its own name, or to the
        /// listed twin; returns how many were checked.
        /// </summary>
        private static int CheckNativeLookup(Type resourcesType, ResourceManager resourceManager,
            Dictionary<string, string> twins)
        {
            var checkedIcons = 0;
            var resourceSet = resourceManager.GetResourceSet(CultureInfo.InvariantCulture, true, true);
            foreach (DictionaryEntry entry in resourceSet)
            {
                if (!(entry.Value is Bitmap bitmap))
                    continue;
                using (bitmap)
                {
                    if (bitmap.Width > ICON_NATIVE_MAX || bitmap.Height > ICON_NATIVE_MAX)
                        continue;
                    var name = (string) entry.Key;
                    var found = DpiIcons.GetIconName(resourcesType, bitmap);
                    if (twins.TryGetValue(name, out var twin))
                        AssertEx.AreEqual(twin, found, $@"{name} should resolve to its pixel twin {twin}");
                    else
                        AssertEx.AreEqual(name, found,
                            $@"{name} resolves to {found ?? @"null"}: identical pixels under two names?");
                    checkedIcons++;
                }
            }
            return checkedIcons;
        }
    }
}
