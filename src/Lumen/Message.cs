using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media.Imaging;
using Lumen.Core;

namespace Lumen;

public sealed record Shot(string Path, BitmapSource Image, BitmapSource? Before = null)
{
    public bool HasBefore => Before is not null;
}
public sealed record Photo(string Path, BitmapSource Thumb);

/// <summary>Everything needed to draw (or redraw) one answer.</summary>
public sealed record Request(string Prompt, Shape Shape, int Count, Photo? Photo, bool Hd, string Style = "Otomatik",
    string? Mask = null, IReadOnlyList<string>? Refs = null, bool Upscale = false, bool Cutout = false)
{
    public bool IsEdit => Photo is not null;
    public int RefCount => Refs?.Count ?? 0;
    public string Details => string.Join(" · ", new[]
    {
        Upscale ? "2× büyütme" : Cutout ? "Arka plan kaldırma" : IsEdit ? "Fotoğraf düzenleme" : $"{Shape.Label} {Shape.Ratio}", Mask is null ? null : "Seçili bölge",
        RefCount == 0 ? null : $"{RefCount} referans", IsEdit || Style == "Otomatik" ? null : Style,
        Count == 1 ? "1 görsel" : $"{Count} görsel", Hd && !IsEdit ? "HD" : null,
    }.Where(s => s is not null));
}

/// <summary>One bubble in the chat: the user's request, or Lumen's answer with its pictures.</summary>
public sealed class Message : INotifyPropertyChanged
{
    public Message(bool isUser, Request request, bool isSystem = false)
    {
        IsUser = isUser;
        Request = request;
        IsSystem = isSystem;
        Images.CollectionChanged += (_, _) => { Raise(nameof(ShowPlaceholders)); Raise(nameof(HasImages)); Raise(nameof(RepeatLabel)); };
    }

    public bool IsUser { get; }
    public bool IsAnswer => !IsUser;
    public bool IsSystem { get; }
    public Request Request { get; }
    public string Prompt => Request.Prompt;
    public bool HasPrompt => Request.Prompt.Length > 0;
    public Shape Shape => Request.Shape;
    public Photo? Photo => Request.Photo;
    public bool HasPhoto => IsUser && Request.Photo is not null;
    public string Details => Request.Details;
    public ObservableCollection<Shot> Images { get; } = [];
    public IEnumerable<int> Placeholders => Enumerable.Range(0, Request.Count);

    public long? Seed { get; set; }
    public string? Source { get; set; }

    string? english;
    public string? English { get => english; set { if (Set(ref english, value)) Raise(nameof(HasEnglish)); } }
    public bool HasEnglish => !string.IsNullOrWhiteSpace(english);

    bool busy, error, compact;
    double progress;
    string status = "";

    public bool IsBusy { get => busy; set { if (Set(ref busy, value)) { Raise(nameof(ShowPlaceholders)); Raise(nameof(CanRepeat)); } } }
    public bool IsError { get => error; set => Set(ref error, value); }
    public double Progress { get => progress; set { if (Set(ref progress, value)) Raise(nameof(IsIndeterminate)); } }
    public bool IsIndeterminate => progress <= 0;
    public string Status { get => status; set => Set(ref status, value); }
    public bool Compact { get => compact; set { if (Set(ref compact, value)) Raise(nameof(Columns)); } }

    BitmapSource? preview;
    /// <summary>Live look at the picture while it forms.</summary>
    public BitmapSource? Preview { get => preview; set { if (Set(ref preview, value)) Raise(nameof(HasPreview)); } }
    public bool HasPreview => preview is not null;
    public string RepeatLabel => Images.Count > 0 ? "Benzerini üret" : "Yeniden çiz";

    public bool ShowPlaceholders => busy && Images.Count == 0;
    public bool HasImages => Images.Count > 0;
    public bool CanRepeat => !busy && !IsSystem;
    public int Columns => compact || Request.Count == 1 ? 1 : 2;

    public event PropertyChangedEventHandler? PropertyChanged;
    void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
    bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name);
        return true;
    }
}

/// <summary>A row in the sidebar.</summary>
public sealed class SessionItem(Session session) : INotifyPropertyChanged
{
    public Session Session { get; } = session;
    public string Title => Session.Title;
    public string Group => SessionStore.GroupOf(Session.Updated, DateTime.Now);
    public void Refresh() { PropertyChanged?.Invoke(this, new(nameof(Title))); PropertyChanged?.Invoke(this, new(nameof(Group))); }
    public event PropertyChangedEventHandler? PropertyChanged;
}
