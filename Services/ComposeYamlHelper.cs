using YamlDotNet.RepresentationModel;

namespace HexCasa.Services;

public class EditableComposeSettings
{
    public string AppName { get; set; } = string.Empty;
    public string PrimaryService { get; set; } = string.Empty;
    public List<string> AllServices { get; set; } = new();
    public string Image { get; set; } = string.Empty;
    public string Restart { get; set; } = "unless-stopped";
    public string WebUiPort { get; set; } = string.Empty;
    public string WebUiIndex { get; set; } = "/";
    public string Icon { get; set; } = string.Empty;
    public string NetworkMode { get; set; } = string.Empty;
    public List<PortMappingRow> Ports { get; set; } = new();
    public List<VolumeMappingRow> Volumes { get; set; } = new();
    public List<EnvVarRow> Environment { get; set; } = new();
}

public class PortMappingRow
{
    public string Host { get; set; } = string.Empty;
    public string Container { get; set; } = string.Empty;
    public string Protocol { get; set; } = "tcp";
}

public class VolumeMappingRow
{
    public string Source { get; set; } = string.Empty;
    public string Target { get; set; } = string.Empty;
    public string Type { get; set; } = "bind";
}

public class EnvVarRow
{
    public string Key { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
}

public static class ComposeYamlHelper
{
    public static EditableComposeSettings Parse(string yaml, string? selectedService = null)
    {
        var result = new EditableComposeSettings();
        if (string.IsNullOrWhiteSpace(yaml)) return result;

        try
        {
            var stream = new YamlStream();
            stream.Load(new StringReader(yaml));
            if (stream.Documents.Count == 0 || stream.Documents[0].RootNode is not YamlMappingNode root)
                return result;

            result.AppName = GetScalar(root, "name");

            if (TryGetMap(root, "x-casaos", out var xCasa))
            {
                result.WebUiPort = GetScalar(xCasa, "port_map");
                result.WebUiIndex = GetScalar(xCasa, "index");
                result.Icon = GetScalar(xCasa, "icon");
                if (string.IsNullOrWhiteSpace(selectedService))
                    selectedService = GetScalar(xCasa, "main");
            }

            if (!TryGetMap(root, "services", out var services) || services.Children.Count == 0)
                return result;

            foreach (var kv in services.Children)
            {
                if (kv.Key is YamlScalarNode sKey && !string.IsNullOrWhiteSpace(sKey.Value))
                    result.AllServices.Add(sKey.Value);
            }

            var svcName = !string.IsNullOrWhiteSpace(selectedService) && result.AllServices.Contains(selectedService)
                ? selectedService
                : result.AllServices.FirstOrDefault() ?? "";
            result.PrimaryService = svcName;

            if (!TryGetMap(services, svcName, out var svc)) return result;

            result.Image = GetScalar(svc, "image");
            result.Restart = GetScalar(svc, "restart");
            if (string.IsNullOrWhiteSpace(result.Restart)) result.Restart = "unless-stopped";
            result.NetworkMode = GetScalar(svc, "network_mode");

            // Ports
            if (TryGetSeq(svc, "ports", out var portsSeq))
            {
                foreach (var item in portsSeq.Children)
                {
                    if (item is YamlMappingNode pm)
                    {
                        result.Ports.Add(new PortMappingRow
                        {
                            Host = GetScalar(pm, "published"),
                            Container = GetScalar(pm, "target"),
                            Protocol = GetScalar(pm, "protocol") is { Length: > 0 } pr ? pr : "tcp"
                        });
                    }
                    else if (item is YamlScalarNode ps && !string.IsNullOrWhiteSpace(ps.Value))
                    {
                        var proto = "tcp";
                        var raw = ps.Value;
                        if (raw.Contains('/'))
                        {
                            var pSplit = raw.Split('/', 2);
                            raw = pSplit[0];
                            proto = pSplit[1];
                        }
                        var parts = raw.Split(':');
                        if (parts.Length >= 2)
                        {
                            result.Ports.Add(new PortMappingRow
                            {
                                Host = parts[^2],
                                Container = parts[^1],
                                Protocol = proto
                            });
                        }
                    }
                }
            }

            // Volumes
            if (TryGetSeq(svc, "volumes", out var volSeq))
            {
                foreach (var item in volSeq.Children)
                {
                    if (item is YamlMappingNode vm)
                    {
                        result.Volumes.Add(new VolumeMappingRow
                        {
                            Source = GetScalar(vm, "source"),
                            Target = GetScalar(vm, "target"),
                            Type = GetScalar(vm, "type") is { Length: > 0 } vt ? vt : "bind"
                        });
                    }
                    else if (item is YamlScalarNode vs && !string.IsNullOrWhiteSpace(vs.Value))
                    {
                        var parts = vs.Value.Split(':');
                        if (parts.Length >= 2)
                        {
                            result.Volumes.Add(new VolumeMappingRow
                            {
                                Source = parts[0],
                                Target = parts[1],
                                Type = "bind"
                            });
                        }
                    }
                }
            }

            // Environment
            if (svc.Children.TryGetValue(new YamlScalarNode("environment"), out var envNode))
            {
                if (envNode is YamlMappingNode envMap)
                {
                    foreach (var kv in envMap.Children)
                    {
                        result.Environment.Add(new EnvVarRow
                        {
                            Key = (kv.Key as YamlScalarNode)?.Value ?? "",
                            Value = (kv.Value as YamlScalarNode)?.Value ?? ""
                        });
                    }
                }
                else if (envNode is YamlSequenceNode envSeq)
                {
                    foreach (var item in envSeq.Children)
                    {
                        if (item is YamlScalarNode es && !string.IsNullOrWhiteSpace(es.Value))
                        {
                            var idx = es.Value.IndexOf('=');
                            if (idx > 0)
                            {
                                result.Environment.Add(new EnvVarRow
                                {
                                    Key = es.Value[..idx],
                                    Value = es.Value[(idx + 1)..]
                                });
                            }
                            else
                            {
                                result.Environment.Add(new EnvVarRow { Key = es.Value, Value = "" });
                            }
                        }
                    }
                }
            }
        }
        catch
        {
            // Fall back gracefully — user can still edit raw YAML directly
        }

        return result;
    }

    public static string ApplyToYaml(string originalYaml, EditableComposeSettings settings)
    {
        var stream = new YamlStream();
        stream.Load(new StringReader(originalYaml));
        if (stream.Documents.Count == 0 || stream.Documents[0].RootNode is not YamlMappingNode root)
            return originalYaml;

        // Update x-casaos WebUI port/index if present (CasaOS requires port_map as a quoted string!)
        if (TryGetMap(root, "x-casaos", out var xCasa))
        {
            if (!string.IsNullOrWhiteSpace(settings.WebUiPort))
            {
                xCasa.Children[new YamlScalarNode("port_map")] = new YamlScalarNode(settings.WebUiPort.Trim())
                {
                    Style = YamlDotNet.Core.ScalarStyle.DoubleQuoted
                };
            }
            if (!string.IsNullOrWhiteSpace(settings.WebUiIndex))
                SetScalar(xCasa, "index", settings.WebUiIndex.Trim());
            if (!string.IsNullOrWhiteSpace(settings.Icon))
                SetScalar(xCasa, "icon", settings.Icon.Trim());
        }

        if (TryGetMap(root, "services", out var services) &&
            !string.IsNullOrWhiteSpace(settings.PrimaryService) &&
            TryGetMap(services, settings.PrimaryService, out var svc))
        {
            if (!string.IsNullOrWhiteSpace(settings.Image))
                SetScalar(svc, "image", settings.Image.Trim());

            if (!string.IsNullOrWhiteSpace(settings.Restart))
                SetScalar(svc, "restart", settings.Restart.Trim());

            // Ports (CasaOS compose spec uses long-form objects: target, published, protocol)
            var validPorts = settings.Ports.Where(p => !string.IsNullOrWhiteSpace(p.Container)).ToList();
            if (validPorts.Count > 0)
            {
                var seq = new YamlSequenceNode();
                foreach (var p in validPorts)
                {
                    var pm = new YamlMappingNode();
                    if (int.TryParse(p.Container.Trim(), out var targetInt))
                        pm.Add("target", new YamlScalarNode(targetInt.ToString()));
                    else
                        pm.Add("target", p.Container.Trim());

                    if (!string.IsNullOrWhiteSpace(p.Host))
                        pm.Add("published", new YamlScalarNode(p.Host.Trim()) { Style = YamlDotNet.Core.ScalarStyle.DoubleQuoted });

                    pm.Add("protocol", string.IsNullOrWhiteSpace(p.Protocol) ? "tcp" : p.Protocol.Trim());
                    seq.Add(pm);
                }
                svc.Children[new YamlScalarNode("ports")] = seq;
            }
            else
            {
                svc.Children.Remove(new YamlScalarNode("ports"));
            }

            // Volumes
            var validVols = settings.Volumes.Where(v => !string.IsNullOrWhiteSpace(v.Source) && !string.IsNullOrWhiteSpace(v.Target)).ToList();
            if (validVols.Count > 0)
            {
                var seq = new YamlSequenceNode();
                foreach (var v in validVols)
                {
                    var vm = new YamlMappingNode
                    {
                        { "type", string.IsNullOrWhiteSpace(v.Type) ? "bind" : v.Type.Trim() },
                        { "source", v.Source.Trim() },
                        { "target", v.Target.Trim() }
                    };
                    seq.Add(vm);
                }
                svc.Children[new YamlScalarNode("volumes")] = seq;
            }
            else
            {
                svc.Children.Remove(new YamlScalarNode("volumes"));
            }

            // Environment
            var validEnv = settings.Environment.Where(e => !string.IsNullOrWhiteSpace(e.Key)).ToList();
            if (validEnv.Count > 0)
            {
                var envSeq = new YamlSequenceNode();
                foreach (var e in validEnv)
                {
                    envSeq.Add(new YamlScalarNode($"{e.Key.Trim()}={e.Value}"));
                }
                svc.Children[new YamlScalarNode("environment")] = envSeq;
            }
            else
            {
                svc.Children.Remove(new YamlScalarNode("environment"));
            }
        }

        using var writer = new StringWriter();
        stream.Save(writer, assignAnchors: false);
        return writer.ToString().TrimEnd('.', '\r', '\n') + "\n";
    }

    private static bool TryGetMap(YamlMappingNode parent, string key, out YamlMappingNode map)
    {
        if (parent.Children.TryGetValue(new YamlScalarNode(key), out var node) && node is YamlMappingNode m)
        {
            map = m;
            return true;
        }
        map = null!;
        return false;
    }

    private static bool TryGetSeq(YamlMappingNode parent, string key, out YamlSequenceNode seq)
    {
        if (parent.Children.TryGetValue(new YamlScalarNode(key), out var node) && node is YamlSequenceNode s)
        {
            seq = s;
            return true;
        }
        seq = null!;
        return false;
    }

    private static string GetScalar(YamlMappingNode parent, string key)
    {
        if (parent.Children.TryGetValue(new YamlScalarNode(key), out var node) && node is YamlScalarNode s)
            return s.Value ?? string.Empty;
        return string.Empty;
    }

    private static void SetScalar(YamlMappingNode parent, string key, string value)
    {
        parent.Children[new YamlScalarNode(key)] = new YamlScalarNode(value);
    }
}
