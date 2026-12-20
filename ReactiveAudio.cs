#if NETCOREAPP
#pragma warning disable 8600, 8601, 8604, 8618, 8625 // Legacy COM outputs are checked after HRESULTs.
#endif

using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Afterglow
{
    /// <summary>
    /// Measures the Windows default playback endpoint only. It does not open a
    /// recording stream, use a microphone, or change system audio controls.
    /// Create, poll, and dispose on one thread (normally the WPF dispatcher).
    /// </summary>
    public sealed class ReactiveAudio : IDisposable
    {
        private const double DeviceCheckInterval = 1.0;
        private const int Render = 0;
        private const int ConsoleRole = 0;
        private const int MultimediaRole = 1;
        private const uint AllComContexts = 23;
        private static readonly Guid MeterInterface = typeof(IAudioMeterInformation).GUID;

        private readonly Stopwatch clock = Stopwatch.StartNew();
        private IMMDeviceEnumerator enumerator;
        private IAudioMeterInformation meter;
        private string endpointId;
        private double nextDeviceCheck;
        private double lastSample;
        private double smoothed;
        private bool sampled;
        private bool disposed;

        public bool IsAvailable { get { return !disposed && meter != null; } }

        /// <summary>Returns the smoothed playback peak on a linear 0–1 scale.</summary>
        public double ReadPeak()
        {
            if (disposed || Environment.OSVersion.Platform != PlatformID.Win32NT)
                return 0;

            double now = clock.Elapsed.TotalSeconds;
            try
            {
                if (now >= nextDeviceCheck)
                {
                    nextDeviceCheck = now + DeviceCheckInterval;
                    RefreshEndpoint();
                }

                if (meter == null)
                    return 0;

                float peak;
                if (meter.GetPeakValue(out peak) < 0)
                {
                    ResetDevice();
                    nextDeviceCheck = now + DeviceCheckInterval;
                    return 0;
                }

                double elapsed = sampled ? now - lastSample : 1.0 / 60.0;
                lastSample = now;
                sampled = true;
                smoothed = FollowPeak(smoothed, peak, elapsed);
                return smoothed;
            }
            catch (COMException)
            {
                ResetDevice();
            }
            catch (InvalidComObjectException)
            {
                ResetDevice();
            }
            catch (InvalidCastException)
            {
                ResetDevice();
            }
            catch (PlatformNotSupportedException)
            {
                ResetDevice();
            }

            nextDeviceCheck = now + DeviceCheckInterval;
            return 0;
        }

        internal static double FollowPeak(double previous, float raw, double elapsed)
        {
            double target = (float.IsNaN(raw) || float.IsInfinity(raw)) ? 0
                : Math.Max(0, Math.Min(1, raw));
            // Transients appear promptly; the slower release softens flicker.
            double tau = target > previous ? 0.026 : 0.205;
            double factor = 1 - Math.Exp(-Math.Max(0, elapsed) / tau);
            double value = previous + (target - previous) * factor;
            return value < 0.001 ? 0 : value;
        }

        private void RefreshEndpoint()
        {
            if (enumerator == null)
                enumerator = (IMMDeviceEnumerator)(object)new MMDeviceEnumeratorComObject();

            IMMDevice device = null;
            object activated = null;
            IntPtr idPointer = IntPtr.Zero;
            try
            {
                int status = enumerator.GetDefaultAudioEndpoint(Render, MultimediaRole, out device);
                if (status < 0 || device == null)
                {
                    Release(device);
                    device = null;
                    status = enumerator.GetDefaultAudioEndpoint(Render, ConsoleRole, out device);
                }
                if (status < 0 || device == null || device.GetId(out idPointer) < 0 ||
                    idPointer == IntPtr.Zero)
                {
                    ClearMeter();
                    return;
                }

                string id = Marshal.PtrToStringUni(idPointer);
                if (meter != null && string.Equals(endpointId, id, StringComparison.Ordinal))
                    return;

                ClearMeter();
                Guid iid = MeterInterface;
                if (device.Activate(ref iid, AllComContexts, IntPtr.Zero, out activated) < 0)
                    return;

                meter = activated as IAudioMeterInformation;
                if (meter != null)
                {
                    endpointId = id;
                    activated = null; // ReadPeak now owns this COM reference.
                }
            }
            finally
            {
                if (idPointer != IntPtr.Zero)
                    Marshal.FreeCoTaskMem(idPointer);
                Release(activated);
                Release(device);
            }
        }

        private void ClearMeter()
        {
            IAudioMeterInformation oldMeter = meter;
            meter = null;
            endpointId = null;
            smoothed = 0;
            sampled = false;
            Release(oldMeter);
        }

        private void ResetDevice()
        {
            ClearMeter();
            IMMDeviceEnumerator oldEnumerator = enumerator;
            enumerator = null;
            Release(oldEnumerator);
        }

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;
            ResetDevice();
        }

        private static void Release(object ownedReference)
        {
            if (ownedReference == null || !Marshal.IsComObject(ownedReference))
                return;
            try { Marshal.ReleaseComObject(ownedReference); }
            catch (InvalidComObjectException) { }
            catch (COMException) { }
        }

        // Native layout follows mmdeviceapi.h and endpointvolume.h. Methods
        // before invoked slots are defined to keep their vtable positions.
        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class MMDeviceEnumeratorComObject { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"),
            InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int flow, uint stateMask, out IntPtr devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"),
            InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            [PreserveSig]
            int Activate(ref Guid iid, uint context, IntPtr activationParams,
                [MarshalAs(UnmanagedType.IUnknown)] out object activated);
            [PreserveSig] int OpenPropertyStore(uint access, out IntPtr store);
            [PreserveSig] int GetId(out IntPtr id);
        }

        [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"),
            InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioMeterInformation
        {
            [PreserveSig] int GetPeakValue(out float peak);
        }
    }
}
