using ArtGallery.Api.DTOs;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using ArtGallery.Api.Services;
using ArtGallery.Api.Services.Interfaces;
using ArtGallery.Api.Authentication;

namespace ArtGallery.Api.Controllers;

[ApiController]
[Route("api/categories")]
[Authorize(Policy = CurrentAdminAuthorization.PolicyName)]
public class CategoryController : ControllerBase
{
    private readonly ICategoryService _categoryService;

    public CategoryController(ICategoryService categoryService)
    {
        _categoryService = categoryService;
    }

    // GET: api/categories
    [HttpGet]
    [AllowAnonymous]
    public async Task<IActionResult> GetAll()
    {
        var categories = await _categoryService.GetAllCategories();
        return Ok(categories);
    }

    // POST: api/categories
    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CategoryCreateDto dto)
    {
        var result = await _categoryService.CreateCategory(dto);
        return result.Status switch
        {
            CategoryCreateStatus.Success => Ok(result.Category),
            CategoryCreateStatus.InvalidInput => BadRequest(result.Error ?? "Category name is required"),
            CategoryCreateStatus.DuplicateSlug => BadRequest(result.Error ?? "Category already exists"),
            _ => throw new InvalidOperationException($"Unexpected category create result: {result.Status}")
        };
    }

    // DELETE: api/categories/{id}
    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id)
    {
        var result = await _categoryService.DeleteCategory(id);
        return result switch
        {
            CategoryDeleteResult.Success => NoContent(),
            CategoryDeleteResult.NotFound => NotFound(),
            _ => throw new InvalidOperationException($"Unexpected category delete result: {result}")
        };
    }
}
