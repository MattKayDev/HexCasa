using System.Text.Json;
using HexCasa.Mobile.Models;

namespace HexCasa.Mobile.Services;

public class ServerProfileStore
{
    private const string ProfilesKey = "hexcasa_server_profiles_v1";
    private const string ActiveIdKey = "hexcasa_active_server_id_v1";

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = false };

    public List<ServerProfile> GetAll()
    {
        var json = Preferences.Default.Get(ProfilesKey, string.Empty);
        if (string.IsNullOrWhiteSpace(json)) return new List<ServerProfile>();
        try
        {
            return JsonSerializer.Deserialize<List<ServerProfile>>(json) ?? new List<ServerProfile>();
        }
        catch
        {
            return new List<ServerProfile>();
        }
    }

    public ServerProfile? GetActive()
    {
        var all = GetAll();
        if (all.Count == 0) return null;
        var activeId = Preferences.Default.Get(ActiveIdKey, string.Empty);
        return all.FirstOrDefault(p => p.Id == activeId) ?? all[0];
    }

    public void SetActive(string id)
    {
        Preferences.Default.Set(ActiveIdKey, id);
    }

    public void Save(ServerProfile profile)
    {
        profile.LocalUrl = ServerProfile.NormalizeUrl(profile.LocalUrl);
        profile.RemoteUrl = ServerProfile.NormalizeUrl(profile.RemoteUrl);
        if (string.IsNullOrWhiteSpace(profile.Name)) profile.Name = "HexCasa Server";

        var all = GetAll();
        var idx = all.FindIndex(p => p.Id == profile.Id);
        if (idx >= 0) all[idx] = profile;
        else all.Add(profile);

        Preferences.Default.Set(ProfilesKey, JsonSerializer.Serialize(all, JsonOpts));
        Preferences.Default.Set(ActiveIdKey, profile.Id);
    }

    public void Delete(string id)
    {
        var all = GetAll();
        all.RemoveAll(p => p.Id == id);
        Preferences.Default.Set(ProfilesKey, JsonSerializer.Serialize(all, JsonOpts));

        var activeId = Preferences.Default.Get(ActiveIdKey, string.Empty);
        if (activeId == id)
        {
            Preferences.Default.Set(ActiveIdKey, all.FirstOrDefault()?.Id ?? string.Empty);
        }
    }
}
