using CloudinaryDotNet;
using CloudinaryDotNet.Actions;

public class CloudinaryService
{
    private readonly Cloudinary _cloudinary;

    public CloudinaryService(IConfiguration config)
    {
        var cloudName = config["Cloudinary:CloudName"];
        var apiKey = config["Cloudinary:ApiKey"];
        var apiSecret = config["Cloudinary:ApiSecret"];

        var missingSettings = new List<string>();
        if (string.IsNullOrWhiteSpace(cloudName))
        {
            missingSettings.Add("Cloudinary:CloudName");
        }

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            missingSettings.Add("Cloudinary:ApiKey");
        }

        if (string.IsNullOrWhiteSpace(apiSecret))
        {
            missingSettings.Add("Cloudinary:ApiSecret");
        }

        if (missingSettings.Count > 0)
        {
            throw new InvalidOperationException(
                $"Cloudinary configuration is missing or blank: {string.Join(", ", missingSettings)}.");
        }

        var account = new Account(
            cloudName,
            apiKey,
            apiSecret
        );

        _cloudinary = new Cloudinary(account);
    }

    public async Task<string> UploadImageAsync(IFormFile file)
    {
        using var stream = file.OpenReadStream();

        var uploadParams = new ImageUploadParams
        {
            File = new FileDescription(file.FileName, stream),
            Folder = "artworks", // folder trên Cloudinary
            UseFilename = true,
            UniqueFilename = true,
            Overwrite = false
        };

        var result = await _cloudinary.UploadAsync(uploadParams);

        return result.SecureUrl.ToString(); // HTTPS URL
    }
}
