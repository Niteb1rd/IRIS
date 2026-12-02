
using System;
using System.Globalization;
using Iris.Core.Detection;
using Iris.Core.Pipeline;

namespace Iris.App.Services;

public sealed partial class LiveDetectionService
{
    private readonly (FinderFile File, string Name, QuantCalibration? Calibration)? _liveFinder;

    private bool PixelPathLoads()
    {
        if (_liveFinder is null)
            return false;
        try
        {
            ShippedModels.CheckReader();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log("Pixel path: off, the shipped reader could not be loaded (" + ex.GetType().Name + ": " + ex.Message + ")");
            return false;
        }

        Log("Read-backed brackets: on (a confirmed plate's bracket needs a read that agreed with its name within a second)");
        Log("Newborn first step: on (a marker's first tracking step searches twice the area; a miss ends it)");
        return true;
    }

    private (FinderFile File, string Name, QuantCalibration? Calibration)? LoadLiveFinder()
    {
        try
        {
            var (file, name, calibration) = ShippedModels.LoadFinder();
            Log("Finder births: " + name + " (finder " + file.Design + ", tau " + file.Tau.ToString("0.##", CultureInfo.InvariantCulture) + ", "
                + "calibration " + calibration.FileName + ", 8-bit where the network takes it) births the markers");
            return (file, name, calibration);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log("Finder births: the shipped finder could not be loaded (" + ex.GetType().Name + ": " + ex.Message + ")");
            return null;
        }
    }

    private readonly BirthCrops _birthCrops = new();
}
