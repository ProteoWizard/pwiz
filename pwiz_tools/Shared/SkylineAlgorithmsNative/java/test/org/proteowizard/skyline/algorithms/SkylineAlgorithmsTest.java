/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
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
package org.proteowizard.skyline.algorithms;

import java.io.IOException;
import java.io.InputStream;
import java.nio.ByteBuffer;
import java.nio.channels.FileChannel;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.StandardCopyOption;
import java.nio.file.StandardOpenOption;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.List;
import java.util.zip.ZipFile;

/**
 * Checks the binding against the native library in the jar it is run with, reading .skyd files from
 * Skyline's test data. Publish-SkylineAlgorithmsJar.ps1 runs it on every jar it builds:
 *   java -cp jna.jar:SkylineAlgorithms.jar:test-classes org.proteowizard.skyline.algorithms.SkylineAlgorithmsTest
 *        pwiz_tools/Skyline tempDirectory
 * The C# library's results are checked by Skyline's SkydFileTest; this checks that the binding gives them.
 */
public class SkylineAlgorithmsTest
{
    /** Zip in pwiz_tools/Skyline, entry: old and new formats, peptides, small molecules and QC traces */
    private static final String[][] SKYD_FILES = {
        {"TestData/Results/WatersCalcurve.zip", "cache/160109_Mix1_calcurve_rep_calcurve_073.skyd"},
        {"TestFunctional/BatchCalibrationGroupComparisonTest.zip", "BatchCalibrationGroupComparisonTest.skyd"},
        {"TestFunctional/ExportMethodDialogTest.zip", "AA-oxylipin-mixture-optimazation_with_sample.skyd"},
        {"TestFunctional/WatersConnectMethodExportTest.zip", "MixedPolarity02.skyd"},
        {"TestFunctional/MultiInjectRescoreTest.zip", "RescoreTest.skyd"},
        {"TestFunctional/RemovePeakFromAllTest.zip", "RemovePeakFromAllTest.skyd"},
        // Its paths have settings after "?"
        {"TestFunctional/InternationalFilenamesTest.zip", "InternationalFilenamesTest.skyd"},
        // Precursors with spectrum filters, as peptides and as small molecules
        {"Test/SkydFileTest.zip", "SpectrumFilter.skyd"},
        {"Test/SkydFileTest.zip", "SpectrumFilterSmallMolecules.skyd"},
    };

    private final List<String> _failures = new ArrayList<>();

    public static void main(String[] args) throws Exception
    {
        SkylineAlgorithmsTest test = new SkylineAlgorithmsTest();
        test.testCalibration();
        test.testLocations();
        test.testSkydFiles(Path.of(args[0]), Path.of(args[1]));
        if (!test._failures.isEmpty())
        {
            test._failures.forEach(failure -> System.out.println("FAILED: " + failure));
            System.exit(1);
        }
        System.out.println("SkylineAlgorithmsTest passed");
    }

    private void check(boolean condition, String message)
    {
        if (!condition)
        {
            _failures.add(message);
        }
    }

    private void checkClose(double expected, double actual, double tolerance, String message)
    {
        check(Math.abs(expected - actual) <= tolerance, message + ": " + actual + ", expected " + expected);
    }

    private void testCalibration() throws Exception
    {
        check(SkylineAlgorithms.getAbiVersion() == SkylineAlgorithms.ABI_VERSION, "ABI version");
        double[] x = {0.125, 0.5, 2, 20, 200};
        double[] y = {10149473.0, 35613772.0, 107822136.0, 916793344.0, 9127215104.0};
        CalibrationCurve logSpace = RegressionFit.LINEAR_IN_LOG_SPACE.fit(x, y, null);
        check(logSpace != null && logSpace.kind() == CalibrationCurve.Kind.LINEAR_IN_LOG_SPACE, "log space fit");
        if (logSpace != null)
        {
            checkClose(.9174, logSpace.slope(), .0001, "log space slope");
            checkClose(.9987, logSpace.rSquared(), .0001, "log space r squared");
            checkClose(20, logSpace.getX(logSpace.getY(20)), 1e-9, "x from y from x");
        }
        CalibrationCurve throughZero = RegressionFit.LINEAR_THROUGH_ZERO.fit(x, y, RegressionWeighting.ONE_OVER_X.getWeights(x));
        check(throughZero != null && throughZero.kind() == CalibrationCurve.Kind.LINEAR && Double.isNaN(throughZero.intercept()),
                "linear through zero has no intercept");
        for (RegressionFit fit : RegressionFit.values())
        {
            check(RegressionFit.fromName(fit.getName()) == fit, "fit name " + fit.getName());
            for (RegressionWeighting weighting : RegressionWeighting.values())
            {
                CalibrationCurve curve = fit.fit(x, y, weighting.getWeights(x));
                check(curve != null, fit + " with " + weighting + " made no curve");
            }
        }
        check(RegressionFit.LINEAR.fit(new double[0], new double[0], null) == null, "a curve from no points");
        check(RegressionFit.fromName("cubic") == null && RegressionWeighting.fromName("1/y") == null, "unknown names");

        double[] bilinearX = {1, 2, 3, 10, 20, 30};
        double[] bilinearY = {5, 5.1, 4.9, 10, 20, 30};
        CalibrationCurve bilinear = RegressionFit.BILINEAR.fit(bilinearX, bilinearY, null);
        check(bilinear != null && bilinear.kind() == CalibrationCurve.Kind.BILINEAR && bilinear.turningPoint() > 3 &&
                bilinear.turningPoint() < 10, "bilinear turning point " + (bilinear == null ? null : bilinear.turningPoint()));
        if (bilinear != null)
        {
            Double lod = bilinear.getLodTurningPoint(bilinearX);
            check(lod != null && lod == bilinear.turningPoint(), "LOD at the turning point " + lod);
            check(bilinear.getLodBlankPlusSdMultiple(new double[0], 3) == null, "LOD from no blanks");
        }
        try
        {
            RegressionFit.LINEAR_IN_LOG_SPACE.fit(new double[] {0, 1}, new double[] {1, 2}, null);
            check(false, "a fit in log space with x 0 failed to fail");
        }
        catch (SkylineAlgorithms.SkylineAlgorithmsException e)
        {
            check(e.getStatus() == SkylineAlgorithms.STATUS_FIT_FAILED, "log space failure status " + e.getStatus());
            check(e.getCode() == SkylineAlgorithms.ERROR_NON_POSITIVE_POINT_IN_LOG_SPACE, "log space failure code " + e.getCode());
            check(e.getMessage() != null && !e.getMessage().isEmpty(), "log space failure message");
        }
    }

    private void testLocations()
    {
        String[][] cases = {
            {"C:\\data\\a.raw", "C:\\data\\a.raw"},
            {"C:\\data\\a.raw?centroid_ms1=true&centroid_ms2=true", "C:\\data\\a.raw"},
            {"C:\\data\\a.wiff|sample 1|0?lockmass_pos=556.28", "C:\\data\\a.wiff|sample 1|0"},
            {"ardia:host=example?id=1", "ardia:host=example?id=1"},
            {"unifi:example?x=1", "unifi:example?x=1"},
            {"waters_connect:example?x=1", "waters_connect:example?x=1"},
        };
        for (String[] locationCase : cases)
        {
            String location = SkydDataFile.locationOf(locationCase[0]);
            check(locationCase[1].equals(location), "location of " + locationCase[0] + " is " + location);
        }
    }

    /** Each data file is found by its path, and by its location */
    private void checkDataFiles(SkydFile skyd, String name)
    {
        for (SkydDataFile dataFile : skyd.getDataFiles())
        {
            check(skyd.findDataFile(dataFile.filePath()) == dataFile, name + " data file by path " + dataFile.filePath());
            SkydDataFile byLocation = skyd.findDataFile(dataFile.location());
            check(byLocation != null && byLocation.location().equals(dataFile.location()),
                    name + " data file by location " + dataFile.location());
        }
        check(skyd.findDataFile("no such file") == null, name + " found a file that is not there");
    }

    private void testSkydFiles(Path skylineDirectory, Path tempDirectory) throws IOException
    {
        check(SkydFile.getNewestReadableVersion() >= 19, "newest readable version");
        int peptides = 0, molecules = 0, qcTraces = 0, decoded = 0, withSettings = 0, predicates = 0;
        for (String[] file : SKYD_FILES)
        {
            Path skydPath = tempDirectory.resolve("SkylineAlgorithmsTest.skyd");
            try (ZipFile zip = new ZipFile(skylineDirectory.resolve(file[0]).toFile());
                 InputStream entry = zip.getInputStream(zip.getEntry(file[1])))
            {
                Files.copy(entry, skydPath, StandardCopyOption.REPLACE_EXISTING);
            }
            String name = file[1];
            try (SkydFile skyd = SkydFile.open(skydPath);
                 FileChannel channel = FileChannel.open(skydPath, StandardOpenOption.READ))
            {
                check(!skyd.getGroups().isEmpty(), name + " has no groups");
                checkDataFiles(skyd, name);
                withSettings += (int) skyd.getDataFiles().stream()
                        .filter(dataFile -> !dataFile.location().equals(dataFile.filePath())).count();
                for (ChromatogramGroup group : skyd.getGroups())
                {
                    String groupName = name + " group " + group.index();
                    check(skyd.getDataFiles().contains(group.dataFile()), groupName + " data file");
                    check(group.storedChromatograms().uncompressedSize() != null, groupName + " uncompressed size");
                    ChromatogramGroupId id = group.id();
                    if (id != null)
                    {
                        for (List<SpectrumFilterPredicate> clause : id.spectrumFilter())
                        {
                            check(!clause.isEmpty(), groupName + " empty spectrum filter clause");
                            for (SpectrumFilterPredicate predicate : clause)
                            {
                                check(predicate.propertyPath() != null && !predicate.propertyPath().isEmpty() &&
                                        predicate.operation() != null && predicate.operand() != null,
                                        groupName + " spectrum filter predicate " + predicate);
                                predicates++;
                            }
                        }
                    }
                    if (id != null && id.target() != null)
                    {
                        if (id.target().isPeptide())
                        {
                            peptides++;
                        }
                        else
                        {
                            molecules++;
                            ChromatogramTarget target = id.target();
                            check(target.formula() != null || target.monoMass() != null, groupName + " molecule has no formula or mass");
                        }
                    }
                    else if (id != null && id.qcTraceName() != null)
                    {
                        qcTraces++;
                        check(group.isWholeFile(), groupName + " QC trace has a precursor");
                    }
                    checkFindGroups(skyd, group, groupName);
                    for (ChromatogramTransition transition : group.transitions())
                    {
                        int found = group.findTransition(transition.productMz(), 0);
                        check(found >= 0 && group.transitions().get(found).productMz() == transition.productMz(),
                                groupName + " findTransition");
                    }
                    if (checkDecode(skyd, channel, group, groupName))
                    {
                        decoded++;
                    }
                }
            }
        }
        check(_rawTimeGroups > 0, "No group with chromatograms that have their own times");
        check(peptides > 0 && molecules > 0 && qcTraces > 0 && decoded > 0 && withSettings > 0 && predicates > 0,
                "Too little tested: peptides " + peptides + ", molecules " + molecules + ", QC traces " + qcTraces +
                        ", decoded " + decoded + ", paths with settings " + withSettings + ", filter predicates " + predicates);
    }

    /** findGroups gives what a scan of every group gives */
    private void checkFindGroups(SkydFile skyd, ChromatogramGroup group, String groupName)
    {
        for (double tolerance : new double[] {0, 0.055, 1.5})
        {
            List<ChromatogramGroup> expected = skyd.getGroups().stream()
                    .filter(g -> g.negativePolarity() == group.negativePolarity() &&
                            Math.abs(g.precursorMz() - group.precursorMz()) <= tolerance)
                    .toList();
            check(expected.equals(skyd.findGroups(group.precursorMz(), group.negativePolarity(), tolerance)),
                    groupName + " findGroups with tolerance " + tolerance);
        }
    }

    /** The chromatograms decoded from the stored bytes are those read from the file */
    private boolean checkDecode(SkydFile skyd, FileChannel channel, ChromatogramGroup group, String groupName)
            throws IOException
    {
        StoredChromatograms stored = group.storedChromatograms();
        if (stored.compressedSize() == 0 || stored.numTransitions() == 0)
        {
            return false;
        }
        List<Chromatogram> read = skyd.readChromatograms(group);
        check(read.size() == group.transitions().size(), groupName + " chromatogram count");
        ByteBuffer bytes = ByteBuffer.allocate(stored.compressedSize());
        channel.read(bytes, stored.offset());
        List<Chromatogram> decoded = stored.decode(bytes.array());
        check(read.size() == decoded.size(), groupName + " decoded count");
        for (int i = 0; i < Math.min(read.size(), decoded.size()); i++)
        {
            Chromatogram a = read.get(i);
            check(a.times().length == a.intensities().length, groupName + " points");
            check(Arrays.equals(a.times(), decoded.get(i).times()) && Arrays.equals(a.intensities(), decoded.get(i).intensities()),
                    groupName + " chromatogram " + i + " decoded differently");
        }

        // Interpolated, every chromatogram has the same times, from the file or from the stored bytes
        List<Chromatogram> interpolated = skyd.readInterpolatedChromatograms(group);
        List<Chromatogram> decodedInterpolated = stored.decodeInterpolated(bytes.array());
        check(interpolated.size() == read.size() && decodedInterpolated.size() == read.size(), groupName + " interpolated count");
        for (int i = 0; i < Math.min(interpolated.size(), decodedInterpolated.size()); i++)
        {
            Chromatogram a = interpolated.get(i);
            check(Arrays.equals(a.times(), interpolated.get(0).times()) && a.intensities().length == a.times().length,
                    groupName + " interpolated chromatogram " + i + " has its own times");
            check(Arrays.equals(a.times(), decodedInterpolated.get(i).times()) &&
                    Arrays.equals(a.intensities(), decodedInterpolated.get(i).intensities()),
                    groupName + " interpolated chromatogram " + i + " decoded differently");
            if (!stored.eachHasOwnTimes())
            {
                check(Arrays.equals(a.intensities(), read.get(i).intensities()),
                        groupName + " interpolating shared times changed chromatogram " + i);
            }
        }
        if (stored.eachHasOwnTimes())
        {
            _rawTimeGroups++;
        }
        return true;
    }

    private int _rawTimeGroups;
}
