using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;

namespace BassNotes;

[SupportedOSPlatform("windows")]
sealed partial class WindowsPlayback(AudioTrack track) : Playback(track) {
	private const uint AutoConvertPcm = 0x80000000;
	private const uint DefaultQualityResampler = 0x08000000;
	private const int BufferMilliseconds = 40;
	private const int RenderFlow = 0;
	private const int MultimediaRole = 1;
	private const int SharedMode = 0;
	private const uint AllClassContexts = 23;
	private const ushort IeeeFloatFormat = 3;

	// Only the render thread advances a range. A late refill from a previous
	// seek can never overwrite the new range's position.
	private sealed class PlaybackRange(int first, int end) {
		public int Next = first;
		public volatile int Position = first;
		public int End { get; } = end;
	}

	private readonly AutoResetEvent wake = new(false);
	private Thread? renderThread;
	private volatile PlaybackRange range = new(0, 0);
	private volatile bool closing;
	private volatile Exception? renderError;
	private static readonly StrategyBasedComWrappers ComWrappers = new();

	public override bool IsPlaying {
		get {
			if (renderError is { } error)
				throw error;
			var current = range;
			return current.Position < current.End;
		}
	}

	public override double Position => (double)range.Position / Track.Rate;

	public override void Play(double start, double end) {
		var (first, last) = GetFrames(start, end);
		range = new(first, last);
		if (renderThread is not null) {
			wake.Set();
			return;
		}
		if (first == last)
			return;

		var thread = new Thread(Render) { IsBackground = true };
		thread.SetApartmentState(ApartmentState.MTA);
		thread.Start();
		renderThread = thread;
	}

	public override void Pause() {
		int frame = range.Position;
		range = new(frame, frame);
	}

	public override void Dispose() {
		if (closing)
			return;
		closing = true;
		wake.Set();
		renderThread?.Join();
		wake.Dispose();
	}

	private void Render() {
		IMMDeviceEnumerator? enumerator = null;
		IMMDevice? endpoint = null;
		IAudioClient? client = null;
		IAudioRenderClient? renderer = null;
		bool comInitialized = false;
		try {
			Marshal.ThrowExceptionForHR(CoInitializeEx(0, 0)); // COINIT_MULTITHREADED
			comInitialized = true;
			// Keep each WASAPI interface and its calls on this render thread.
			Guid enumeratorClass = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
			Guid enumeratorId = typeof(IMMDeviceEnumerator).GUID;
			Marshal.ThrowExceptionForHR(CoCreateInstance(in enumeratorClass, 0, AllClassContexts, in enumeratorId, out nint enumeratorPointer));
			enumerator = WrapOwned<IMMDeviceEnumerator>(enumeratorPointer);
			enumerator.GetDefaultAudioEndpoint(RenderFlow, MultimediaRole, out nint endpointPointer);
			endpoint = WrapOwned<IMMDevice>(endpointPointer);
			Guid audioClientId = typeof(IAudioClient).GUID;
			endpoint.Activate(in audioClientId, AllClassContexts, 0, out nint clientPointer);
			client = WrapOwned<IAudioClient>(clientPointer);
			var format = new WaveFormat {
				FormatTag = IeeeFloatFormat,
				Channels = 1,
				SamplesPerSecond = (uint)Track.Rate,
				BytesPerSecond = (uint)Track.Rate * sizeof(float),
				BlockAlign = sizeof(float),
				BitsPerSample = 32
			};
			client.Initialize(SharedMode, AutoConvertPcm | DefaultQualityResampler, BufferMilliseconds * TimeSpan.TicksPerMillisecond, 0, in format, 0);
			client.GetBufferSize(out uint bufferFrames);
			Guid renderClientId = typeof(IAudioRenderClient).GUID;
			client.GetService(in renderClientId, out nint rendererPointer);
			renderer = WrapOwned<IAudioRenderClient>(rendererPointer);

			// WASAPI may allocate more than requested. Bound the audio left
			// to play from the previous range when seeking.
			int target = Math.Min((int)bufferFrames, Track.Rate * BufferMilliseconds / 1000);
			if (closing)
				return;
			Refill(renderer, target, 0);
			client.Start();
			try {
				while (!closing) {
					client.GetCurrentPadding(out uint padding);
					bool active = Refill(renderer, target, (int)padding);
					wake.WaitOne(active ? 10 : Timeout.Infinite);
				}
			}
			finally {
				client.Stop();
			}
		}
		catch (Exception ex) {
			renderError = new IOException($"Windows audio playback failed. {ex.Message}", ex);
		}
		finally {
			if (renderer is not null)
				((ComObject)(object)renderer).FinalRelease();
			if (client is not null)
				((ComObject)(object)client).FinalRelease();
			if (endpoint is not null)
				((ComObject)(object)endpoint).FinalRelease();
			if (enumerator is not null)
				((ComObject)(object)enumerator).FinalRelease();
			if (comInitialized)
				CoUninitialize();
		}
	}

	// Wrap each owned native out pointer, then release its original reference.
	// Unique wrappers allow deterministic cleanup on the render thread.
	private static T WrapOwned<T>(nint pointer) where T : class {
		ComObject? wrapper = null;
		try {
			wrapper = (ComObject)ComWrappers.GetOrCreateObjectForComInstance(pointer, CreateObjectFlags.UniqueInstance);
			return (T)(object)wrapper;
		}
		catch {
			wrapper?.FinalRelease();
			throw;
		}
		finally {
			Marshal.Release(pointer);
		}
	}

	[LibraryImport("ole32.dll")]
	private static partial int CoInitializeEx(nint reserved, uint flags);

	[LibraryImport("ole32.dll")]
	private static partial void CoUninitialize();

	[LibraryImport("ole32.dll")]
	private static partial int CoCreateInstance(in Guid classId, nint outer, uint context, in Guid interfaceId, out nint instance);

	private bool Refill(IAudioRenderClient renderer, int target, int padding) {
		var current = range;
		// Padding can include audio queued before the latest seek.
		current.Position = Math.Max(current.Position, current.Next - padding);
		if (current.Position == current.End)
			return false;

		int count = Math.Min(current.End - current.Next, target - padding);
		if (count <= 0)
			return true;

		renderer.GetBuffer((uint)count, out nint buffer);
		bool copied = false;
		try {
			Marshal.Copy(Track.Samples, current.Next, buffer, count);
			copied = true;
		}
		finally {
			renderer.ReleaseBuffer(copied ? (uint)count : 0, 0);
		}
		current.Next += count;
		return true;
	}

	[StructLayout(LayoutKind.Sequential, Pack = 2)]
	internal struct WaveFormat {
		public ushort FormatTag, Channels;
		public uint SamplesPerSecond, BytesPerSecond;
		public ushort BlockAlign, BitsPerSample, ExtraSize;
	}

	// COM declarations retain the native vtable order, including unused methods.
	[GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper), Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
	internal partial interface IMMDeviceEnumerator {
		void EnumAudioEndpoints(int dataFlow, uint stateMask, out nint devices);
		void GetDefaultAudioEndpoint(int dataFlow, int role, out nint endpoint);
	}

	[GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper), Guid("D666063F-1587-4E43-81F1-B948E807363F")]
	internal partial interface IMMDevice {
		void Activate(in Guid iid, uint context, nint activationParams, out nint instance);
	}

	[GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper), Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2")]
	internal partial interface IAudioClient {
		void Initialize(int shareMode, uint flags, long bufferDuration, long periodicity, in WaveFormat format, nint sessionGuid);
		void GetBufferSize(out uint bufferFrames);
		void GetStreamLatency(out long latency);
		void GetCurrentPadding(out uint padding);
		void IsFormatSupported(int shareMode, in WaveFormat format, out nint closestMatch);
		void GetMixFormat(out nint format);
		void GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
		void Start();
		void Stop();
		void Reset();
		void SetEventHandle(nint handle);
		void GetService(in Guid iid, out nint service);
	}

	[GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper), Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2")]
	internal partial interface IAudioRenderClient {
		void GetBuffer(uint frames, out nint buffer);
		void ReleaseBuffer(uint frames, uint flags);
	}
}
