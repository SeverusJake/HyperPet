using System.Text.Json.Serialization;
using HyperPet.Core.Pet;

namespace HyperPet.Core.Notifications;

/// <param name="RecordedAt">When HyperPet received the alert; history retention counts from here.</param>
public sealed record NotificationHistoryEntry(Guid Id, PetAlert Alert, DateTimeOffset RecordedAt)
{
    /// <summary>First non-empty line of the body, for one-line list display.</summary>
    [JsonIgnore]
    public string BodyPreview =>
        Alert.Body.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? string.Empty;
}
