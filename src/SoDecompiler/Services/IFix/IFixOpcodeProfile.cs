using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;

namespace SoDecompiler.Services;

public sealed class IFixOpcodeProfile
{
    private static readonly Lazy<IReadOnlyList<IFixOpcodeProfile>> Profiles = new(LoadBuiltIn);

    public string Name { get; init; } = string.Empty;
    public ulong Magic { get; init; }
    public string Source { get; init; } = string.Empty;
    public IReadOnlyList<string> CodeNames { get; init; } = [];

    public string GetCodeName(int code) =>
        code >= 0 && code < CodeNames.Count ? CodeNames[code] : $"Code{code}";

    public static IReadOnlyList<IFixOpcodeProfile> BuiltIn => Profiles.Value;

    public static IFixOpcodeProfile? Find(ulong magic) =>
        BuiltIn.FirstOrDefault(profile => profile.Magic == magic);

    private static IReadOnlyList<IFixOpcodeProfile> LoadBuiltIn()
    {
        Assembly assembly = typeof(IFixOpcodeProfile).Assembly;
        string? resourceName = assembly
            .GetManifestResourceNames()
            .FirstOrDefault(name => name.EndsWith("IFixProfiles.json", StringComparison.Ordinal));
        if (resourceName is null)
        {
            return [];
        }

        using Stream? stream = assembly.GetManifestResourceStream(resourceName);
        if (stream is null)
        {
            return [];
        }

        ProfileRoot? root = JsonSerializer.Deserialize<ProfileRoot>(
            stream,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        if (root?.Profiles is null)
        {
            return [];
        }

        var profiles = new List<IFixOpcodeProfile>();
        foreach (ProfileDto dto in root.Profiles)
        {
            if (!TryParseMagic(dto.Magic, out ulong magic) || dto.Codes.Count == 0)
            {
                continue;
            }

            profiles.Add(new IFixOpcodeProfile
            {
                Name = dto.Name,
                Magic = magic,
                Source = dto.Source,
                CodeNames = dto.Codes
            });
        }

        return profiles;
    }

    private static bool TryParseMagic(string? text, out ulong magic)
    {
        magic = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string value = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? text[2..]
            : text;
        return ulong.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out magic);
    }

    private sealed class ProfileRoot
    {
        public List<ProfileDto> Profiles { get; set; } = [];
    }

    private sealed class ProfileDto
    {
        public string Name { get; set; } = string.Empty;
        public string Magic { get; set; } = string.Empty;
        public string Source { get; set; } = string.Empty;
        public List<string> Codes { get; set; } = [];
    }
}
