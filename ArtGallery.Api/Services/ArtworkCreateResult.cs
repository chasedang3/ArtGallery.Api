namespace ArtGallery.Api.Services;

public class ArtworkCreateResult
{
    public bool Success { get; set; }
    public Guid? ArtworkId { get; set; }
    public string? Error { get; set; }
}