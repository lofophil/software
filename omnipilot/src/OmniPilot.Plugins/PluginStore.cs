using System.Text.Json;
using Microsoft.Data.Sqlite;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Store;

namespace OmniPilot.Plugins;

/// <summary>core 已建好的 plugins 表。</summary>
internal sealed class PluginStore(IDatabase db)
{
    public List<PluginRecord> All()
    {
        using var c = db.Open();
        using var cmd = c.Command("SELECT id,name,transport,command_or_url,version,license,tools_json,tools_hash,enabled FROM plugins ORDER BY id");
        using var r = cmd.ExecuteReader();
        var list = new List<PluginRecord>();
        while (r.Read())
            list.Add(new(r.GetInt64(0), new(r.GetString(1), r.GetString(2) == "http" ? PluginTransport.Http : PluginTransport.Stdio, r.GetString(3)), r.GetString(4), r.GetString(5),
                JsonSerializer.Deserialize<List<PluginTool>>(r.GetString(6), CoreJson.Options) ?? [], r.GetString(7), r.GetInt64(8) == 1));
        return list;
    }

    private static (string, object?)[] Values(PluginPreview p) =>
        [("$n", p.Source.Name), ("$t", p.Source.Transport == PluginTransport.Http ? "http" : "stdio"), ("$c", p.Source.Target), ("$v", p.Version), ("$l", p.License),
         ("$j", JsonSerializer.Serialize(p.Tools, CoreJson.Options)), ("$h", p.Hash)];

    /// <summary>新安装的插件一律停用。</summary>
    public PluginRecord Insert(PluginPreview p)
    {
        using var c = db.Open();
        long id = c.Scalar("INSERT INTO plugins(name,transport,command_or_url,version,license,tools_json,tools_hash,enabled) VALUES($n,$t,$c,$v,$l,$j,$h,0) RETURNING id", Values(p));
        return new(id, p.Source, p.Version, p.License, p.Tools, p.Hash, false);
    }

    public PluginRecord Update(long id, PluginPreview p)
    {
        using var c = db.Open();
        c.Exec("UPDATE plugins SET name=$n,transport=$t,command_or_url=$c,version=$v,license=$l,tools_json=$j,tools_hash=$h,enabled=0 WHERE id=$i", [.. Values(p), ("$i", id)]);
        return new(id, p.Source, p.Version, p.License, p.Tools, p.Hash, false);
    }

    public void SetEnabled(long id, bool on) { using var c = db.Open(); c.Exec("UPDATE plugins SET enabled=$e WHERE id=$i", ("$e", on ? 1 : 0), ("$i", id)); }
    public void Delete(long id) { using var c = db.Open(); c.Exec("DELETE FROM plugins WHERE id=$i", ("$i", id)); }
}
