
using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows.Threading;
using Iris.Core.Assay;
using Iris.Core.Lookup;
using Iris.Core.Detection;
using Iris.Core.Mining;
using Iris.Core.Pipeline;
using Iris.Core.Overlay;
using OpenCvSharp;

namespace Iris.App.Services;

public sealed partial class LiveDetectionService
{
    private void KeepReadCrop(Mat image, string name)
    {
        if (++_readCropsKept > _pipe.ReadCropsPerRun)
            return;
        var copy = image.Clone();
        var folder = Path.Combine(_services.Paths.LogsFolder, "reads");
        var file = string.Create(CultureInfo.InvariantCulture, $"{DateTime.Now:yyyyMMdd-HHmmss-fff}_{name}.png");
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                Directory.CreateDirectory(folder);
                Cv2.ImWrite(Path.Combine(folder, file), copy);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OpenCVException)
            {
            }
            finally
            {
                copy.Dispose();
            }
        });
    }

    private void KeepVerifiedReadCrop(Mat image, string name)
    {
        if (++_verifiedCropsKept > _pipe.VerifiedCropsPerRun)
            return;
        var copy = image.Clone();
        var folder = Path.Combine(_services.Paths.LogsFolder, "reads", "verified");
        var file = string.Create(CultureInfo.InvariantCulture, $"{DateTime.Now:yyyyMMdd-HHmmss-fff}_{name}.png");
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                Directory.CreateDirectory(folder);
                Cv2.ImWrite(Path.Combine(folder, file), copy);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OpenCVException)
            {
            }
            finally
            {
                copy.Dispose();
            }
        });
    }

    private void KeepMiningCrop(Mat image, Rect region, int windowWidth, int windowHeight, SignalRead read, string reason)
    {
        if (Interlocked.Increment(ref _miningCropsKept) > _mining.KeptCropsPerRun)
            return;
        WriteMiningCrop(Path.Combine(_services.Paths.LogsFolder, "mining"), image, region, windowWidth, windowHeight, read, reason);
    }

    private static void WriteMiningCrop(string folder, Mat image, Rect region, int windowWidth, int windowHeight, SignalRead read, string reason)
    {
        var copy = image.Clone();
        var digits = MiningBoxReader.NumberDigits(read.Text);
        var text = digits.Length == 0 ? "none" : digits;
        var name = string.Create(
            CultureInfo.InvariantCulture,
            $"{DateTime.Now:yyyyMMdd-HHmmss-fff}_{text}_{read.State}_{reason}_x{region.X}y{region.Y}w{windowWidth}h{windowHeight}.png");
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                Directory.CreateDirectory(folder);
                Cv2.ImWrite(Path.Combine(folder, name), copy);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OpenCVException)
            {
            }
            finally
            {
                copy.Dispose();
            }
        });
    }

    private void KeepAssayPanel(Mat image, AssayState state, string sidecar)
    {
        if (++_assayPanelsKept > AssaySettings.Default.KeptPanelsPerRun)
            return;
        var copy = image.Clone();
        var folder = Path.Combine(_services.Paths.LogsFolder, "assay");
        var stem = string.Create(CultureInfo.InvariantCulture, $"{DateTime.Now:yyyyMMdd-HHmmss-fff}_q{state.Quality}");
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                Directory.CreateDirectory(folder);
                Cv2.ImWrite(Path.Combine(folder, stem + ".png"), copy);
                File.WriteAllText(Path.Combine(folder, stem + ".json"), sidecar);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OpenCVException)
            {
            }
            finally
            {
                copy.Dispose();
            }
        });
    }

    private void KeepLossGroup(LossGroup group)
    {
        var slot = group.Unsure ? 1 : 0;
        var written = Interlocked.Increment(ref _lossGroupsKept[slot]) <= _pipe.LossGroupsPerFolder;
        _stats?.AddLossGroup(group.Unsure, written);
        if (!written)
        {
            group.Dispose();
            return;
        }

        var folder = Path.Combine(_services.Paths.LogsFolder, "loss", "mining");
        if (group.Unsure)
            folder = Path.Combine(folder, "unsure");
        var stem = string.Create(CultureInfo.InvariantCulture, $"{DateTime.Now:yyyyMMdd-HHmmss-fff}_{LossGroup.FileSafe(group.Label)}");
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                Directory.CreateDirectory(folder);
                foreach (var shot in group.Shots)
                    Cv2.ImWrite(Path.Combine(folder, stem + "_" + shot.Role + ".png"), shot.Image);
                File.WriteAllText(Path.Combine(folder, stem + ".json"), group.Sidecar);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OpenCVException)
            {
            }
            finally
            {
                group.Dispose();
            }
        });
    }
}
