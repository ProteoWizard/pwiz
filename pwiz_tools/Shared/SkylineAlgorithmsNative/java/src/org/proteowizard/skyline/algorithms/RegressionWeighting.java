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

/**
 * How the standards of a calibration curve are weighted, named as Skyline writes them in documents.
 */
public enum RegressionWeighting
{
    NONE("none"),
    ONE_OVER_X("1/x"),
    ONE_OVER_X_SQUARED("1/(x*x)");

    private final String _name;

    RegressionWeighting(String name)
    {
        _name = name;
    }

    /** The name in Skyline documents */
    public String getName()
    {
        return _name;
    }

    /** The weight of a standard at concentration x */
    public double getWeight(double x)
    {
        return switch (this)
        {
            case NONE -> 1;
            case ONE_OVER_X -> 1 / x;
            case ONE_OVER_X_SQUARED -> 1 / (x * x);
        };
    }

    /** The weights of standards at concentrations x */
    public double[] getWeights(double[] x)
    {
        double[] weights = new double[x.length];
        for (int i = 0; i < x.length; i++)
        {
            weights[i] = getWeight(x[i]);
        }
        return weights;
    }

    /** The weighting with a name from a Skyline document; null for a name this library does not know */
    public static RegressionWeighting fromName(String name)
    {
        for (RegressionWeighting weighting : values())
        {
            if (weighting._name.equals(name))
            {
                return weighting;
            }
        }
        return null;
    }
}
