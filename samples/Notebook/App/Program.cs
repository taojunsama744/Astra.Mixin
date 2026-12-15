using Notebook;

var a = new Note();
var b = new Note("travel");
a.Write("sky");
b.Write("river");
a.Write("moon");
Console.WriteLine($"A={a.Read()} B={b.Read()}");

namespace Notebook
{
    // The unmodified app stores only the latest text.
    public sealed class Note
    {
        private string _text = "";
        public string Title { get; }

        public Note() : this("draft") { }
        public Note(string title) => Title = title;
        public void Write(string text) => _text = text;
        public string Read() => $"{Title}({_text})";
    }
}
