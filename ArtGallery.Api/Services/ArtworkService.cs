using ArtGallery.Api.DTOs;
using ArtGallery.Api.Entities;
using ArtGallery.Api.Repositories.Interfaces;
using ArtGallery.Api.Services.Interfaces;

namespace ArtGallery.Api.Services;

public class ArtworkService : IArtworkService
{
    private const int DefaultPageSize = 12;

    private readonly IArtworkRepository _artworkRepository;
    private readonly ICategoryRepository _categoryRepository;

    public ArtworkService(
        IArtworkRepository artworkRepository,
        ICategoryRepository categoryRepository)
    {
        _artworkRepository = artworkRepository;
        _categoryRepository = categoryRepository;
    }

    public async Task<List<ArtworkListDto>> GetPaginatedArtworks(
        int page,
        int pageSize,
        string? search,
        Guid? categoryId,
        ArtworkType? type)
    {
        page = page < 1 ? 1 : page;
        pageSize = pageSize <= 0 ? DefaultPageSize : pageSize;

        var artworks = await _artworkRepository.GetPaginatedArtworks(
            page,
            pageSize,
            search,
            categoryId,
            type);

        return artworks.Select(MapToArtworkListDto).ToList();
    }

    public Task<int> CountArtworks(
        string? search,
        Guid? categoryId,
        ArtworkType? type)
    {
        return _artworkRepository.CountArtworks(search, categoryId, type);
    }

    public async Task<ArtworkDto?> GetArtworkById(Guid id)
    {
        var artwork = await _artworkRepository.GetArtworkById(id);
        return artwork is null ? null : MapToArtworkDto(artwork);
    }

    public async Task<ArtworkCreateResult> CreateArtwork(ArtworkCreateUpdateDto dto)
    {
        if (dto is null)
        {
            return new ArtworkCreateResult
            {
                Success = false,
                Error = "Artwork data is required"
            };
        }

        var invalidFields = new List<string>();
        if (string.IsNullOrWhiteSpace(dto.Title))
        {
            invalidFields.Add("Title");
        }

        if (string.IsNullOrWhiteSpace(dto.ImageUrl))
        {
            invalidFields.Add("ImageUrl");
        }

        if (invalidFields.Count > 0)
        {
            return new ArtworkCreateResult
            {
                Success = false,
                Error = $"{string.Join(" and ", invalidFields)} {(invalidFields.Count == 1 ? "is" : "are")} required"
            };
        }

        var categoryIds = dto.CategoryIds?.Distinct().ToList() ?? new List<Guid>();
        var existingCategoryIds = await _categoryRepository.GetExistingCategoryIds(categoryIds);

        if (existingCategoryIds.Count != categoryIds.Count)
        {
            return new ArtworkCreateResult
            {
                Success = false,
                Error = "One or more categories are invalid"
            };
        }

        var artwork = new Artwork
        {
            Id = Guid.NewGuid(),
            Title = dto.Title,
            Description = dto.Description,
            Price = dto.Price,
            ImageUrl = dto.ImageUrl,
            Type = dto.Type,
            IsAvailable = dto.IsAvailable,
            CreatedAt = DateTime.UtcNow,
            ArtworkCategories = new List<ArtworkCategory>()
        };

        foreach (var categoryId in existingCategoryIds)
        {
            artwork.ArtworkCategories.Add(new ArtworkCategory
            {
                ArtworkId = artwork.Id,
                CategoryId = categoryId
            });
        }

        await _artworkRepository.AddAsync(artwork);
        await _artworkRepository.SaveChangesAsync();

        return new ArtworkCreateResult
        {
            Success = true,
            ArtworkId = artwork.Id
        };
    }

    public async Task<ArtworkUpdateResult> UpdateArtwork(Guid id, ArtworkCreateUpdateDto dto)
    {
        if (dto is null ||
            string.IsNullOrWhiteSpace(dto.Title) ||
            string.IsNullOrWhiteSpace(dto.ImageUrl))
        {
            return ArtworkUpdateResult.InvalidInput;
        }

        var artwork = await _artworkRepository.GetArtworkForUpdate(id);
        if (artwork is null)
        {
            return ArtworkUpdateResult.NotFound;
        }

        artwork.Title = dto.Title;
        artwork.Description = dto.Description;
        artwork.Price = dto.Price;
        artwork.ImageUrl = dto.ImageUrl;
        artwork.Type = dto.Type;
        artwork.IsAvailable = dto.IsAvailable;

        var selectedCategoryIds = dto.CategoryIds?.Distinct().ToHashSet() ?? new HashSet<Guid>();
        var validCategoryIds = (await _categoryRepository.GetExistingCategoryIds(selectedCategoryIds.ToList()))
            .ToHashSet();

        var relationshipsToRemove = artwork.ArtworkCategories
            .Where(artworkCategory => !selectedCategoryIds.Contains(artworkCategory.CategoryId))
            .ToList();

        foreach (var relationship in relationshipsToRemove)
        {
            artwork.ArtworkCategories.Remove(relationship);
        }

        var retainedCategoryIds = artwork.ArtworkCategories
            .Select(artworkCategory => artworkCategory.CategoryId)
            .ToHashSet();

        foreach (var categoryId in validCategoryIds)
        {
            if (!retainedCategoryIds.Contains(categoryId))
            {
                artwork.ArtworkCategories.Add(new ArtworkCategory
                {
                    ArtworkId = artwork.Id,
                    CategoryId = categoryId
                });
            }
        }

        await _artworkRepository.SaveChangesAsync();
        return ArtworkUpdateResult.Success;
    }

    public async Task<bool> DeleteArtwork(Guid id)
    {
        var artwork = await _artworkRepository.GetArtworkForUpdate(id);
        if (artwork is null)
        {
            return false;
        }

        _artworkRepository.Delete(artwork);
        await _artworkRepository.SaveChangesAsync();
        return true;
    }

    private static ArtworkListDto MapToArtworkListDto(Artwork artwork)
    {
        return new ArtworkListDto
        {
            Id = artwork.Id,
            Title = artwork.Title,
            Description = artwork.Description,
            CreatedAt = artwork.CreatedAt,
            ImageUrl = artwork.ImageUrl,
            Type = artwork.Type,
            Price = artwork.Price,
            Categories = MapCategories(artwork)
        };
    }

    private static ArtworkDto MapToArtworkDto(Artwork artwork)
    {
        return new ArtworkDto
        {
            Id = artwork.Id,
            Title = artwork.Title,
            Description = artwork.Description,
            Price = artwork.Price,
            ImageUrl = artwork.ImageUrl,
            Type = artwork.Type,
            Categories = MapCategories(artwork)
        };
    }

    private static List<CategoryDto> MapCategories(Artwork artwork)
    {
        return artwork.ArtworkCategories
            .Where(artworkCategory => artworkCategory.Category is not null)
            .Select(artworkCategory => new CategoryDto
            {
                Id = artworkCategory.Category.Id,
                Name = artworkCategory.Category.Name
            })
            .ToList();
    }
}