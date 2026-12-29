using System.IO;
using System.Linq;
using System.Text;
using Content.Shared._WG.NpcUnits;
using Robust.Shared.ContentPack;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.Manager;
using Robust.Shared.Serialization.Markdown;
using Robust.Shared.Serialization.Markdown.Mapping;
using Robust.Shared.Utility;
using YamlDotNet.RepresentationModel;

namespace Content.Client._WG.NpcUnits;

public sealed partial class WGNpcUnitClientSystem
{
    [Dependency] private IResourceManager _resources = default!;
    [Dependency] private ISerializationManager _serialization = default!;

    private static readonly ResPath SaveFolder = new("/NpcUnits");

    /// <summary>The admin's saved units by name, read from their data folder.</summary>
    public List<WGNpcUnitSave> LoadSaves()
    {
        var saves = new List<WGNpcUnitSave>();
        var data = _resources.UserData;
        if (!data.Exists(SaveFolder))
            return saves;

        foreach (var name in data.DirectoryEntries(SaveFolder))
        {
            if (!name.EndsWith(".yml"))
                continue;

            var path = SaveFolder / name;
            try
            {
                if (!data.TryReadAllText(path, out var text))
                    continue;

                var yaml = new YamlStream();
                yaml.Load(new StringReader(text));
                var save = _serialization.Read<WGNpcUnitSave>(yaml.Documents[0].RootNode.ToDataNode(),
                    notNullableOverride: true);
                if (save.Name.Length > 0)
                    saves.Add(save);
            }
            catch (Exception e)
            {
                Log.Warning($"Reading saved NPC unit {path} failed: {e.Message}");
            }
        }

        return saves.OrderBy(save => save.Name).ToList();
    }

    /// <summary>Writes a unit to its own file, over one of the same name. False if it couldn't be written.</summary>
    public bool Save(WGNpcUnitSave save)
    {
        try
        {
            var data = _resources.UserData;
            if (!data.Exists(SaveFolder))
                data.CreateDir(SaveFolder);

            data.WriteAllText(PathOf(save.Name), _serialization.WriteValue(save, notNullableOverride: true).ToString());
            return true;
        }
        catch (Exception e)
        {
            Log.Warning($"Saving NPC unit {save.Name} failed: {e.Message}");
            return false;
        }
    }

    public void DeleteSave(string name)
    {
        var path = PathOf(name);
        if (_resources.UserData.Exists(path))
            _resources.UserData.Delete(path);
    }

    /// <summary>Drops IDs the game no longer has from a saved unit. Returns the ones dropped.</summary>
    public List<string> Repair(WGNpcUnitSave save)
    {
        var gone = new List<string>();
        var config = save.Config;
        Prune(config.Species, gone);
        Prune(config.Outfits, gone);
        Prune(config.Hostile, gone);
        Prune(config.Friendly, gone);

        if (!_proto.HasIndex(config.Faction))
        {
            gone.Add(config.Faction);
            config.Faction = new WGNpcUnitConfig().Faction;
        }

        if (save.Preset is { } preset && !_proto.HasIndex(preset))
        {
            gone.Add(preset);
            save.Preset = null;
        }

        if (config.Names is { } names && !_proto.HasIndex(names))
        {
            gone.Add(names);
            config.Names = null;
        }

        config.Weapon = Keep(config.Weapon, gone);
        config.Sidearm = Keep(config.Sidearm, gone);
        config.Suit = Keep(config.Suit, gone);
        return gone;
    }

    private void Prune<T>(List<ProtoId<T>> ids, List<string> gone) where T : class, IPrototype
    {
        for (var i = ids.Count - 1; i >= 0; i--)
        {
            if (_proto.HasIndex(ids[i]))
                continue;

            gone.Add(ids[i]);
            ids.RemoveAt(i);
        }
    }

    private EntProtoId? Keep(EntProtoId? id, List<string> gone)
    {
        if (id is not { } known || _proto.HasIndex(known))
            return id;

        gone.Add(known);
        return null;
    }

    private static ResPath PathOf(string name)
    {
        var file = new StringBuilder();
        foreach (var letter in name.ToLowerInvariant())
        {
            file.Append(char.IsLetterOrDigit(letter) || letter == '-' ? letter : '_');
        }

        return SaveFolder / $"{file}.yml";
    }
}
