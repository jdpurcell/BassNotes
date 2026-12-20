using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;

namespace BassNotes;

[SupportedOSPlatform("windows")]
sealed partial class WindowsPlayback(AudioTrack track) : Playback(track) {
	private const uint AutoConvertPcm = 0x80000000;
	private const uint DefaultQualityResampler = 0x08000000;
	private const int BufferMilliseconds = 50;
	private const int RenderFlow = 0;
	private const int MultimediaRole = 1;
	private const int SharedMode = 0;
	private const uint AllClassContexts = 23;
	private const ushort IeeeFloatFormat = 3;

	// Only the render thread advances a range. A late refill from a previous
	// seek can never overwrite the new range's position.
	private sealed class PlaybackRange(int first, int end) {
		public int First { get; } = first;
		public int Next = first;
		public volatile int Position = first;
		public int End = end;
	}

	private readonly object transport = new();
	private bool started;
	private PlaybackRange output = new(0, 0);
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
		SetRange(first, last);
		if (started || first == last)
			return;

		var thread = new Thread(Render) { IsBackground = true };
		thread.SetApartmentState(ApartmentState.MTA);
		thread.Start();
		started = true;
	}

	private void SetRange(int first, int end) {
		lock (transport) {
			range = new(first, end);
			Monitor.Pulse(transport);
		}
	}

	public override void Pause() {
		int frame = range.Position;
		SetRange(frame, frame);
	}

	public override void Dispose() {
		closing = true;
		Pause();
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
			Refill(renderer, range, target, 0);
			client.Start();
			try {
				while (true) {
					var current = range;
					client.GetCurrentPadding(out uint padding);
					bool active = Refill(renderer, current, target, (int)padding);
					lock (transport) {
						if (current != range)
							continue;
						if (closing && !active)
							break;
						Monitor.Wait(transport, active ? 10 : Timeout.Infinite);
					}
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

	private bool Refill(IAudioRenderClient renderer, PlaybackRange current, int target, int padding) {
		// Finish the previous range before starting a seek or draining on shutdown.
		if (output != current) {
			output.End = FadeOutEnd(output.First, output.Next, output.End);
			int count = Math.Min(output.End - output.Next, target - padding);
			if (count > 0) {
				WriteFrames(renderer, count);
				padding += count;
			}
			if (output.Next < output.End)
				return true;
			output = current;
		}

		// Padding can include audio queued before the latest seek.
		current.Position = Math.Max(current.Position, current.Next - padding);
		int available = Math.Min(current.End - current.Next, target - padding);
		if (available > 0)
			WriteFrames(renderer, available);
		return current.Position < current.End || padding > 0;
	}

	private void WriteFrames(IAudioRenderClient renderer, int count) {
		renderer.GetBuffer((uint)count, out nint buffer);
		bool copied = false;
		try {
			CopyFrames(buffer, output.First, output.Next, count, output.End);
			copied = true;
		}
		finally {
			renderer.ReleaseBuffer(copied ? (uint)count : 0, 0);
		}
		output.Next += count;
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
