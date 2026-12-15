using Studio;

var studio = new Session();
studio.Record();
Console.WriteLine($"played={studio.Played} marked={studio.Marked}");

namespace Studio
{
    public sealed class Session
    {
        public int Played;
        public int Last;
        public int Marked;

        public void Record()
        {
            Play(1);
            Start();
            Play(2);
            Play(3);
            Pause();
            Play(4);
            Resume();
            Play(5);
            Stop();
            Play(6);
        }

        public void Play(int track) { Played++; Last = track; }
        public void Start() { }
        public void Pause() { }
        public void Resume() { }
        public void Stop() { }
    }
}
