using System.Text;

namespace ModBridge.Esp;

/// <summary>Listagem legível de registros (comando <c>dump</c>): para inspecionar o gerado e os vanilla.</summary>
public static class Dump
{
    public static string Records(IEnumerable<Record> records, bool hex)
    {
        var sb = new StringBuilder();
        foreach (var r in records)
        {
            sb.AppendLine($"{r.Type} {r.FormId:X8} flags={r.Flags:X8} ver={r.FormVersion} {r.EditorId}");
            foreach (var s in r.Subrecords)
            {
                sb.Append($"  {s.Type} [{s.Data.Length}]");
                if (s.Type == "VMAD")
                {
                    sb.AppendLine();
                    AppendVmad(sb, s.Data, r.Type == "QUST");
                    continue;
                }

                if (IsText(s.Data))
                {
                    sb.Append($" \"{Sig.Text.GetString(s.Data).TrimEnd('\0')}\"");
                }
                else if (hex || s.Data.Length <= 64)
                {
                    sb.Append(' ').Append(Convert.ToHexString(s.Data.Length > 512 ? s.Data[..512] : s.Data));
                }

                sb.AppendLine();
            }
        }

        return sb.ToString();
    }

    private static void AppendVmad(StringBuilder sb, byte[] data, bool isQuest)
    {
        try
        {
            var vmad = Vmad.Decode(data, isQuest);
            AppendScripts(sb, vmad.Scripts, "    ");
            if (vmad.Aliases is not null)
            {
                sb.AppendLine($"    fragmentos {vmad.FragmentCount} \"{vmad.FragmentFile}\"");
            }
            foreach (var alias in vmad.Aliases ?? [])
            {
                sb.AppendLine($"    alias {alias.AliasId} (quest {alias.QuestFormId:X8})");
                AppendScripts(sb, alias.Scripts, "      ");
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
        {
            sb.AppendLine($"    (VMAD não decodificado: {ex.Message})");
        }
    }

    private static void AppendScripts(StringBuilder sb, IEnumerable<VmadScript> scripts, string indent)
    {
        foreach (var script in scripts)
        {
            sb.AppendLine($"{indent}script {script.Name}");
            foreach (var p in script.Properties)
            {
                var value = p.Value is VmadObject o ? $"{o.FormId:X8} alias {o.AliasId}" : p.Value.ToString();
                sb.AppendLine($"{indent}  {p.Name}: {p.Type} = {value}");
            }
        }
    }

    private static bool IsText(byte[] data) =>
        data.Length > 1 && data[^1] == 0 && data[..^1].All(b => b is >= 0x20 and < 0x7F or >= 0xA0);
}
