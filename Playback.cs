namespace BassNotes;

abstract class Playback(AudioTrack track) : IDisposable {
	private const int FadeMilliseconds = 4;
	private readonly int fadeFrames = Math.Max(1, (int)Math.Round(track.Rate * FadeMilliseconds / 1000.0));
	protected AudioTrack Track { get; } = track;

	public static Playback Open(AudioTrack track) {
		if (OperatingSystem.IsMacOS())
			return new MacPlayback(track);
		if (OperatingSystem.IsWindows())
			return new WindowsPlayback(track);
		throw new PlatformNotSupportedException("Playback is available on macOS and Windows.");
	}

	protected (int First, int End) GetFrames(double start, double end) {
		int first = Track.FrameAt(start);
		int last = Math.Max(first, Track.FrameAt(end));
		return (first, last);
	}

	// Only append a tail if this range has already sent audio to the device.
	protected int FadeOutEnd(int first, int next, int end) =>
		next == first ? next : next + Math.Min(fadeFrames, end - next);

	protected unsafe void CopyFrames(nint buffer, int first, int start, int count, int end) {
		var samples = new Span<float>((void*)buffer, count);
		Track.Samples.AsSpan(start, count).CopyTo(samples);
		if (start - first >= fadeFrames && end - (start + count) >= fadeFrames)
			return;

		// Use the nearer boundary so overlapping fades form a single ramp up and down.
		for (int i = 0; i < count; i++) {
			int frame = start + i;
			int distance = Math.Min(frame - first, end - 1 - frame);
			if (distance < fadeFrames)
				samples[i] *= (float)distance / fadeFrames;
		}
	}

	public abstract bool IsPlaying { get; }
	public abstract double Position { get; }
	public abstract void Play(double start, double end);
	public abstract void Pause();
	public abstract void Dispose();
}
