using ArtGallery.Api.DTOs;
using ArtGallery.Api.Entities;
using ArtGallery.Api.Services;

namespace ArtGallery.Api.Services.Interfaces;

public interface IArtworkService
{
    Task<List<ArtworkListDto>> GetPaginatedArtworks(
        int page,
        int pageSize,
        string? search,
        Guid? categoryId,
        ArtworkType? type);

    Task<int> CountArtworks(
        string? search,
        Guid? categoryId,
        ArtworkType? type);

    Task<ArtworkDto?> GetArtworkById(Guid id);

    Task<ArtworkCreateResult> CreateArtwork(ArtworkCreateUpdateDto dto);

    Task<ArtworkUpdateResult> UpdateArtwork(Guid id, ArtworkCreateUpdateDto dto);

    Task<bool> DeleteArtwork(Guid id);
}