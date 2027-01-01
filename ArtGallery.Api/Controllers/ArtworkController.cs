using ArtGallery.Api.DTOs;
using ArtGallery.Api.Entities;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using ArtGallery.Api.Services;
using ArtGallery.Api.Services.Interfaces;
using ArtGallery.Api.Authentication;

namespace ArtGallery.Api.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    [Authorize(Policy = CurrentAdminAuthorization.PolicyName)]
    public class ArtworksController : ControllerBase
    {
        private readonly IArtworkService _artworkService;

        public ArtworksController(IArtworkService artworkService)
        {
            _artworkService = artworkService;
        }

        // GET: api/artworks
        // Supports paging, search, category filter, type filter, all=true
        [HttpGet]
        [AllowAnonymous]
        public async Task<IActionResult> GetArtworks(
            int page = 1,
            int pageSize = 12,
            string? search = null,
            Guid? categoryId = null,
            ArtworkType? type = null,
            bool all = false
        )
        {
            page = page < 1 ? 1 : page;
            pageSize = pageSize <= 0 ? 12 : pageSize;

            if (all)
            {
                var totalItems = await _artworkService.CountArtworks(search, categoryId, type);
                var list = await _artworkService.GetPaginatedArtworks(
                    1,
                    Math.Max(totalItems, 1),
                    search,
                    categoryId,
                    type);

                return Ok(list);
            }

            // ===== PAGING =====
            var totalItemsForPage = await _artworkService.CountArtworks(search, categoryId, type);
            var artworks = await _artworkService.GetPaginatedArtworks(
                page,
                pageSize,
                search,
                categoryId,
                type);

            return Ok(new
            {
                page,
                pageSize,
                totalItems = totalItemsForPage,
                totalPages = (int)Math.Ceiling(totalItemsForPage / (double)pageSize),
                items = artworks
            });
        }

        // GET: api/artworks/{id}
        [HttpGet("{id:guid}")]
        [AllowAnonymous]
        public async Task<ActionResult> GetArtwork(Guid id)
        {
            var artwork = await _artworkService.GetArtworkById(id);

            if (artwork == null)
                return NotFound();

            return Ok(artwork);
        }

        // POST: api/artworks
        [HttpPost]
        public async Task<IActionResult> CreateArtwork([FromBody] ArtworkCreateUpdateDto dto)
        {
            var result = await _artworkService.CreateArtwork(dto);
            if (!result.Success)
            {
                return BadRequest(result.Error);
            }

            var artworkId = result.ArtworkId!.Value;
            return CreatedAtAction(nameof(GetArtwork), new { id = artworkId }, new { id = artworkId });
        }

        // PUT: api/artworks/{id}
        [HttpPut("{id}")]
        public async Task<IActionResult> UpdateArtwork(Guid id, ArtworkCreateUpdateDto dto)
        {
            var result = await _artworkService.UpdateArtwork(id, dto);
            return result switch
            {
                ArtworkUpdateResult.Success => NoContent(),
                ArtworkUpdateResult.NotFound => NotFound(),
                ArtworkUpdateResult.InvalidInput => BadRequest(),
                _ => throw new InvalidOperationException($"Unexpected artwork update result: {result}")
            };
        }

        // DELETE: api/artworks/{id}
        [HttpDelete("{id:guid}")]
        public async Task<IActionResult> DeleteArtwork(Guid id)
        {
            var deleted = await _artworkService.DeleteArtwork(id);
            if (!deleted)
                return NotFound();

            return NoContent();
        }
    }
}
