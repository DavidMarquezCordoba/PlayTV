using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace PlayTV
{
    // Captura lo que suena en el PC (WASAPI "loopback") como PCM de 48 kHz,
    // 16 bits, estéreo, para mandarlo junto con la pantalla.
    static class SystemAudio
    {
        // Escribe audio sin interrupciones. La captura va en un hilo aparte: si
        // Windows o el antivirus la retienen (o no hay sonido), se envía silencio
        // para que el vídeo no se quede esperando.
        public static void CopyTo(Stream output, Func<bool> keepGoing)
        {
            var chunks = new Queue<byte[]>();
            bool stop = false;
            var recorder = new Thread(() =>
            {
                try { Record(chunks, () => !Volatile.Read(ref stop)); }
                catch (COMException) { } // sin dispositivo de sonido o acceso denegado
                catch (InvalidCastException) { }
            }) { IsBackground = true };
            recorder.Start();

            try
            {
                var clock = Stopwatch.StartNew();
                long written = 0; // en muestras estéreo
                var silence = new byte[4800 * 4];
                while (keepGoing())
                {
                    byte[] chunk = null;
                    lock (chunks) if (chunks.Count > 0) chunk = chunks.Dequeue();
                    if (chunk == null && clock.ElapsedMilliseconds * 48 - written > 9600) chunk = silence;
                    if (chunk == null) { output.Flush(); Thread.Sleep(10); continue; }
                    output.Write(chunk, 0, chunk.Length);
                    written += chunk.Length / 4;
                }
            }
            finally { Volatile.Write(ref stop, true); }
        }

        static void Record(Queue<byte[]> chunks, Func<bool> keepGoing)
        {
            IAudioClient client = null;
            IAudioCaptureClient capture = null;
            IntPtr format = IntPtr.Zero;
            try
            {
                var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
                IMMDevice device;
                Check(enumerator.GetDefaultAudioEndpoint(0, 0, out device));

                object service;
                var id = typeof(IAudioClient).GUID;
                Check(device.Activate(ref id, 23, IntPtr.Zero, out service));
                client = (IAudioClient)service;

                var wave = new WaveFormat { Tag = 1, Channels = 2, Rate = 48000, BytesPerSecond = 192000, BlockAlign = 4, Bits = 16 };
                format = Marshal.AllocHGlobal(Marshal.SizeOf(wave));
                Marshal.StructureToPtr(wave, format, false);
                // LOOPBACK | AUTOCONVERTPCM | SRC_DEFAULT_QUALITY
                Check(client.Initialize(0, unchecked((int)0x88020000), 10000000, 0, format, IntPtr.Zero));

                id = typeof(IAudioCaptureClient).GUID;
                Check(client.GetService(ref id, out service));
                capture = (IAudioCaptureClient)service;
                Check(client.Start());

                while (keepGoing())
                {
                    int frames;
                    Check(capture.GetNextPacketSize(out frames));
                    if (frames == 0) { Thread.Sleep(10); continue; }

                    IntPtr data;
                    int flags;
                    long devicePosition, time;
                    Check(capture.GetBuffer(out data, out frames, out flags, out devicePosition, out time));
                    var chunk = new byte[frames * 4];
                    if ((flags & 2) == 0) Marshal.Copy(data, chunk, 0, chunk.Length);
                    Check(capture.ReleaseBuffer(frames));
                    lock (chunks)
                    {
                        chunks.Enqueue(chunk);
                        while (chunks.Count > 50) chunks.Dequeue(); // no acumular retraso
                    }
                }
                client.Stop();
            }
            finally
            {
                if (capture != null) Marshal.ReleaseComObject(capture);
                if (client != null) Marshal.ReleaseComObject(client);
                if (format != IntPtr.Zero) Marshal.FreeHGlobal(format);
            }
        }

        static void Check(int result) { if (result < 0) Marshal.ThrowExceptionForHR(result); }

        [StructLayout(LayoutKind.Sequential, Pack = 2)]
        struct WaveFormat
        {
            public short Tag, Channels;
            public int Rate, BytesPerSecond;
            public short BlockAlign, Bits, Extra;
        }

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        class MMDeviceEnumerator { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out IntPtr devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid id, int context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
        }

        [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioClient
        {
            [PreserveSig] int Initialize(int shareMode, int flags, long bufferDuration, long periodicity, IntPtr format, IntPtr session);
            [PreserveSig] int GetBufferSize(out int frames);
            [PreserveSig] int GetStreamLatency(out long latency);
            [PreserveSig] int GetCurrentPadding(out int frames);
            [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
            [PreserveSig] int GetMixFormat(out IntPtr format);
            [PreserveSig] int GetDevicePeriod(out long normal, out long minimum);
            [PreserveSig] int Start();
            [PreserveSig] int Stop();
            [PreserveSig] int Reset();
            [PreserveSig] int SetEventHandle(IntPtr handle);
            [PreserveSig] int GetService(ref Guid id, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
        }

        [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioCaptureClient
        {
            [PreserveSig] int GetBuffer(out IntPtr data, out int frames, out int flags, out long devicePosition, out long time);
            [PreserveSig] int ReleaseBuffer(int frames);
            [PreserveSig] int GetNextPacketSize(out int frames);
        }
    }
}
