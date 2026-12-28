
using ArtGallery.Api.Data;
using ArtGallery.Api.Entities;
using ArtGallery.Api.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace ArtGallery.Api.Repositories;

public class ArtworkRepository : IArtworkRepository
{
    private readonly AppDbContext _context;

    public ArtworkRepository(AppDbContext context)
    {
        _context = context;
    }

    // Get paginated artworks with filters
    public async Task<List<Artwork>> GetPaginatedArtworks(
        int page,
        int pageSize,
        string? search,
        Guid? categoryId,
        ArtworkType? type)
    {
        var query = _context.Artworks
            .AsNoTracking()
            .Include(a => a.ArtworkCategories)
            .ThenInclude(ac => ac.Category)
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(search))
        {
            query = query.Where(a =>
                EF.Functions.Like(a.Title, $"%{search}%") ||
                EF.Functions.Like(a.Description ?? "", $"%{search}%"));
        }

        if (categoryId.HasValue)
        {
            query = query.Where(a =>
                a.ArtworkCategories.Any(ac =>
                    ac.CategoryId == categoryId.Value));
        }

        if (type.HasValue)
        {
            query = query.Where(a => a.Type == type.Value);
        }

        return await query
            .OrderByDescending(a => a.CreatedAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();
    }

    // Count artworks with filters
    public async Task<int> CountArtworks(
        string? search,
        Guid? categoryId,
        ArtworkType? type)
    {
        var query = _context.Artworks.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(search))
        {
            query = query.Where(a =>
                EF.Functions.Like(a.Title, $"%{search}%") ||
                EF.Functions.Like(a.Description ?? "", $"%{search}%"));
        }

        if (categoryId.HasValue)
        {
            query = query.Where(a =>
                a.ArtworkCategories.Any(ac =>
                    ac.CategoryId == categoryId.Value));
        }

        if (type.HasValue)
        {
            query = query.Where(a => a.Type == type.Value);
        }

        return await query.CountAsync();
    }

    // Get artwork by ID
    public async Task<Artwork?> GetArtworkById(Guid id)
    {
        return await _context.Artworks
            .AsNoTracking()
            .Include(a => a.ArtworkCategories)
            .ThenInclude(ac => ac.Category)
            .FirstOrDefaultAsync(a => a.Id == id);
    }

    // Get tracked artwork for update
    public async Task<Artwork?> GetArtworkForUpdate(Guid id)
    {
        return await _context.Artworks
            .Include(a => a.ArtworkCategories)
            .ThenInclude(ac => ac.Category)
            .FirstOrDefaultAsync(a => a.Id == id);
    }

    // Add artwork
    public async Task AddAsync(Artwork artwork)
    {
        await _context.Artworks.AddAsync(artwork);
    }

    // Delete artwork
    public void Delete(Artwork artwork)
    {
        _context.Artworks.Remove(artwork);
    }

    // Save changes
    public async Task<int> SaveChangesAsync()
    {
        return await _context.SaveChangesAsync();
    }
}
