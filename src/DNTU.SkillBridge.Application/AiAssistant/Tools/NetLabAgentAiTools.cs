using System.Text.Json;

namespace DNTU.SkillBridge.Application.AiAssistant.Tools;

// 8 công cụ trình duyệt theo lô dành riêng cho bề mặt `net-lab` (Không gian Thiết kế & Triển khai Hạ tầng Mạng – Server 2D/3D)
// trên DNTU TeamWorkspace. Được AiClientToolAvailability chặn chặt chỉ cấp khi clientApp='teamworkspace'
// và surfaces chứa 'net-lab'.

public sealed class NetReadTool : ClientUiAgentToolBase
{
    public override string Name => "net_read";
    public override string Description => "Đọc trạng thái dự án Hạ tầng Mạng & Server đang mở: overview (thiết bị, dây, chế độ), hardware_bom (CPU/RAM/RAID/NIC/PSU và lỗi POST), ports_links (trạng thái up/down từng cổng), running_config, routing_mac_vlan, protocol_neighbors (OSPF/EIGRP/BGP/STP/HSRP), pdu_events và dc3d. Luôn gọi trước khi sửa.";
    public override JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "sections": {
              "type": "array",
              "items": { "type": "string", "enum": ["overview", "hardware_bom", "ports_links", "running_config", "routing_mac_vlan", "protocol_neighbors", "pdu_events", "dc3d", "diagnostics", "grade"] }
            },
            "deviceId": { "type": "string", "description": "Lọc chi tiết một thiết bị." },
            "reason": { "type": "string" }
          }
        }
        """);
}

public sealed class NetCatalogTool : ClientUiAgentToolBase
{
    public override string Name => "net_catalog";
    public override string Description => "Tra danh mục thiết bị Cisco, Server 1U/2U/Tower, linh kiện CPU/RAM/RAID/NIC/PSU, module HWIC/NIM/SFP, chuẩn cáp và 15 mẫu kiến trúc hạ tầng doanh nghiệp.";
    public override JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "kind": { "type": "string", "enum": ["devices", "modules", "server_parts", "cables", "labs"] },
            "query": { "type": "string" },
            "reason": { "type": "string" }
          }
        }
        """);
}

public sealed class NetHardwareTool : ClientUiAgentToolBase
{
    public override string Name => "net_hardware";
    public override string Description => "Lắp ráp phần cứng Server và module Cisco theo lô: toggle_power, set_lid, install_cpu, install_ram, install_drive, set_drive_health, create_raid, install_pcie, install_psu, install_cisco_module, mount_rack. Trả ngay kết quả POST và danh sách cổng mới.";
    public override JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "deviceId": { "type": "string" },
            "ops": {
              "type": "array",
              "items": {
                "type": "object",
                "properties": {
                  "op": { "type": "string", "enum": ["toggle_power", "set_lid", "install_cpu", "install_ram", "install_drive", "set_drive_health", "create_raid", "install_pcie", "install_psu", "install_cisco_module", "mount_rack"] },
                  "slot": { "type": "string" },
                  "index": { "type": "integer" },
                  "partId": { "type": "string" },
                  "cooler": { "type": "boolean" },
                  "powerOn": { "type": "boolean" },
                  "lidOpen": { "type": "boolean" },
                  "health": { "type": "string", "enum": ["online", "missing", "failed"] },
                  "raidLevel": { "type": "string", "enum": ["RAID0", "RAID1", "RAID5", "RAID10"] },
                  "bays": { "type": "array", "items": { "type": "integer" } },
                  "uStart": { "type": "integer" },
                  "rackId": { "type": "string" }
                },
                "required": ["op"]
              }
            },
            "reason": { "type": "string" }
          },
          "required": ["deviceId", "ops"]
        }
        """);
}

public sealed class NetTopologyTool : ClientUiAgentToolBase
{
    public override string Name => "net_topology";
    public override string Description => "Dựng sơ đồ mạng 2D theo lô: clear, add_device, move_device, remove_device, connect (hỗ trợ dceEnd cho serial), disconnect, add_zone (vẽ vùng VLAN/DMZ/Branch/Office), remove_zone, auto_layout (tự căn bố cục chống đè nhãn).";
    public override JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "ops": {
              "type": "array",
              "items": {
                "type": "object",
                "properties": {
                  "op": { "type": "string", "enum": ["clear", "add_device", "move_device", "remove_device", "connect", "disconnect", "add_zone", "remove_zone", "auto_layout"] },
                  "id": { "type": "string" },
                  "modelId": { "type": "string" },
                  "name": { "type": "string" },
                  "label": { "type": "string" },
                  "color": { "type": "string" },
                  "x": { "type": "integer" },
                  "y": { "type": "integer" },
                  "w": { "type": "integer" },
                  "h": { "type": "integer" },
                  "serverPreset": { "type": "string", "enum": ["ready", "barebone"] },
                  "from": { "type": "string", "description": "deviceIdOrName:portId" },
                  "to": { "type": "string", "description": "deviceIdOrName:portId" },
                  "cableType": { "type": "string", "enum": ["auto", "console", "straight", "crossover", "fiber-sm", "fiber-mm", "serial-dce-dte", "coax", "power-ac"] },
                  "dceEnd": { "type": "string", "enum": ["A", "B"] },
                  "linkId": { "type": "string" }
                },
                "required": ["op"]
              }
            },
            "reason": { "type": "string" }
          },
          "required": ["ops"]
        }
        """);
}

public sealed class NetCliTool : ClientUiAgentToolBase
{
    public override string Name => "net_cli";
    public override string Description => "Gửi lô lệnh Cisco IOS CLI tới một thiết bị Router/Switch/ASA. Trả output đầy đủ kèm thông báo lỗi nếu sai cú pháp.";
    public override JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "deviceId": { "type": "string" },
            "commands": { "type": "array", "items": { "type": "string" } },
            "reason": { "type": "string" }
          },
          "required": ["deviceId", "commands"]
        }
        """);
}

public sealed class NetDesktopTool : ClientUiAgentToolBase
{
    public override string Name => "net_desktop";
    public override string Description => "Cấu hình IP/DHCP/Gateway/DNS của PC/Laptop/Server, dịch vụ Server (HTTP/HTML, DHCP Pool, DNS, AAA/RADIUS, FTP/TFTP/Syslog/NTP), WLC/AP/Wi-Fi (WPA2-PSK/Enterprise) và chạy kiểm thử ping/dns/http/ssh.";
    public override JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "deviceId": { "type": "string" },
            "portId": { "type": "string" },
            "useDhcp": { "type": "boolean" },
            "ip": { "type": "string" },
            "mask": { "type": "string" },
            "gateway": { "type": "string" },
            "dns": { "type": "string" },
            "enableHttp": { "type": "boolean" },
            "httpHtml": { "type": "string" },
            "enableDhcp": { "type": "boolean" },
            "dhcpPool": {
              "type": "object",
              "properties": {
                "name": { "type": "string" },
                "network": { "type": "string" },
                "mask": { "type": "string" },
                "defaultRouter": { "type": "string" },
                "dnsServer": { "type": "string" },
                "startIp": { "type": "string" },
                "maxUsers": { "type": "integer" }
              }
            },
            "enableDns": { "type": "boolean" },
            "dnsRecord": { "type": "object", "properties": { "name": { "type": "string" }, "value": { "type": "string" }, "type": { "type": "string", "enum": ["A", "AAAA", "CNAME", "MX", "NS", "PTR"] } } },
            "enableAaa": { "type": "boolean" },
            "aaaClient": { "type": "object", "properties": { "name": { "type": "string" }, "ip": { "type": "string" }, "secret": { "type": "string" }, "type": { "type": "string", "enum": ["RADIUS", "TACACS"] } } },
            "aaaUser": { "type": "object", "properties": { "username": { "type": "string" }, "password": { "type": "string" } } },
            "enableFtp": { "type": "boolean" },
            "enableTftp": { "type": "boolean" },
            "enableSyslog": { "type": "boolean" },
            "enableNtp": { "type": "boolean" },
            "wlcConfig": {
              "type": "object",
              "properties": {
                "managementIp": { "type": "string" },
                "wlans": {
                  "type": "array",
                  "items": {
                    "type": "object",
                    "properties": {
                      "id": { "type": "integer" },
                      "ssid": { "type": "string" },
                      "vlan": { "type": "integer" },
                      "security": { "type": "string", "enum": ["open", "wpa2-psk", "wpa2-enterprise"] },
                      "psk": { "type": "string" },
                      "radiusServer": { "type": "string" }
                    }
                  }
                },
                "joinedApIds": { "type": "array", "items": { "type": "string" } }
              }
            },
            "wireless": {
              "type": "object",
              "properties": {
                "enabled": { "type": "boolean" },
                "ssid": { "type": "string" },
                "channel": { "type": "integer" },
                "security": { "type": "string", "enum": ["open", "wpa2-psk", "wpa2-enterprise"] },
                "psk": { "type": "string" },
                "radiusIp": { "type": "string" },
                "radiusUser": { "type": "string" },
                "radiusPass": { "type": "string" },
                "rangeMeters": { "type": "number" }
              }
            },
            "probeTarget": { "type": "string" },
            "probeProtocol": { "type": "string", "enum": ["ICMP", "DNS", "HTTP", "SSH"] },
            "reason": { "type": "string" }
          },
          "required": ["deviceId"]
        }
        """);
}

public sealed class NetPhysical3dTool : ClientUiAgentToolBase
{
    public override string Name => "net_physical3d";
    public override string Description => "Điều khiển khung nhìn 2D Logic / 2D Lắp Server / 3D Phòng Máy Data Center (mở cửa tủ Rack, chọn góc camera overview/rack/office, mở nắp Server 3D, đổi góc nhìn).";
    public override JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "viewport": { "type": "string", "enum": ["logical", "physical", "dc3d", "split"] },
            "cameraPreset": { "type": "string", "enum": ["overview", "rack", "office"] },
            "rackDoorOpen": { "type": "boolean" },
            "rackId": { "type": "string" },
            "selectDeviceId": { "type": "string" },
            "reason": { "type": "string" }
          }
        }
        """);
}

public sealed class NetSimTool : ClientUiAgentToolBase
{
    public override string Name => "net_sim";
    public override string Description => "Điều khiển mô phỏng triển khai mạng: set_mode (realtime/simulation), play_simulation (tự động phát gói tin trên 2D/3D), pause_simulation, fast_forward_30s, load_lab (áp dụng mẫu kiến trúc), diagnose (kiểm tra sức khỏe hệ thống), save, undo, redo.";
    public override JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "action": { "type": "string", "enum": ["set_mode", "play_simulation", "pause_simulation", "fast_forward_30s", "load_lab", "diagnose", "grade", "save", "undo", "redo"] },
            "mode": { "type": "string", "enum": ["realtime", "simulation"] },
            "fromIndex": { "type": "integer" },
            "speed": { "type": "number" },
            "labId": { "type": "string" },
            "reason": { "type": "string" }
          },
          "required": ["action"]
        }
        """);
}
