namespace tinypod.Services;

/// <summary>How the app reaches the internet.</summary>
public enum ProxyMode
{
    /// <summary>No proxy at all: every request goes straight out.</summary>
    None,

    /// <summary>The proxy of the system.</summary>
    System,

    /// <summary>A proxy of the user's own.</summary>
    Custom,
}
