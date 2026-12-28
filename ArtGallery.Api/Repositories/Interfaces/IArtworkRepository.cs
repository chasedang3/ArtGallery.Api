
using ArtGallery.Api.Entities;

namespace ArtGallery.Api.Repositories.Interfaces;

public interface IArtworkRepository
{
    Task<List<Artwork>> GetPaginatedArtworks(
        int page,
        int pageSize,
        string? search,
        Guid? categoryId,
        ArtworkType? type);

    Task<int> CountArtworks(
        string? search,
        Guid? categoryId,
        ArtworkType? type);

    Task<Artwork?> GetArtworkById(Guid id);

    Task<Artwork?> GetArtworkForUpdate(Guid id);

    Task AddAsync(Artwork artwork);

    void Delete(Artwork artwork);

    Task<int> SaveChangesAsync();
}
