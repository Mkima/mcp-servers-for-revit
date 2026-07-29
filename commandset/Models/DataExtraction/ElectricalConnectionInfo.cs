using Newtonsoft.Json;
using System.Collections.Generic;

namespace RevitMCPCommandSet.Models.DataExtraction
{
    public class ElectricalElementInfo
    {
        [JsonProperty("id")]
        public string Id { get; set; }

        [JsonProperty("element_type")]
        public string ElementType { get; set; }

        [JsonProperty("family_name")]
        public string FamilyName { get; set; }

        [JsonProperty("type_name")]
        public string TypeName { get; set; }

        [JsonProperty("location_cm")]
        public CoordinatesCm LocationCm { get; set; }

        [JsonProperty("circuits")]
        public List<string> Circuits { get; set; } = new List<string>();

        [JsonProperty("connected_to")]
        public List<string> ConnectedTo { get; set; } = new List<string>();
    }

    public class CircuitInfo
    {
        [JsonProperty("id")]
        public string Id { get; set; }

        [JsonProperty("name")]
        public string Name { get; set; }

        [JsonProperty("connected_element_ids")]
        public List<string> ConnectedElementIds { get; set; } = new List<string>();
    }

    public class PanelInfo
    {
        [JsonProperty("id")]
        public string Id { get; set; }

        [JsonProperty("name")]
        public string Name { get; set; }

        [JsonProperty("family_name")]
        public string FamilyName { get; set; }

        [JsonProperty("voltage")]
        public double Voltage { get; set; }

        [JsonProperty("circuits")]
        public List<CircuitInfo> Circuits { get; set; } = new List<CircuitInfo>();
    }

    public class CableRouteInfo
    {
        [JsonProperty("id")]
        public string Id { get; set; }

        [JsonProperty("category")]
        public string Category { get; set; }

        [JsonProperty("family_name")]
        public string FamilyName { get; set; }

        [JsonProperty("start_point_cm")]
        public CoordinatesCm StartPointCm { get; set; }

        [JsonProperty("end_point_cm")]
        public CoordinatesCm EndPointCm { get; set; }
    }

    public class ElectricalConnectionsSummary
    {
        [JsonProperty("total_switches")]
        public int TotalSwitches { get; set; }

        [JsonProperty("total_lamps")]
        public int TotalLamps { get; set; }

        [JsonProperty("total_outlets")]
        public int TotalOutlets { get; set; }

        [JsonProperty("unconnected_count")]
        public int UnconnectedCount { get; set; }
    }

    public class ElectricalConnectionsResult
    {
        [JsonProperty("success")]
        public bool Success { get; set; }

        [JsonProperty("message")]
        public string Message { get; set; }

        [JsonProperty("room_id")]
        public string RoomId { get; set; }

        [JsonProperty("elements")]
        public List<ElectricalElementInfo> Elements { get; set; } = new List<ElectricalElementInfo>();

        [JsonProperty("unconnected_elements")]
        public List<string> UnconnectedElements { get; set; } = new List<string>();

        [JsonProperty("panels")]
        public List<PanelInfo> Panels { get; set; } = new List<PanelInfo>();

        [JsonProperty("cable_routes")]
        public List<CableRouteInfo> CableRoutes { get; set; } = new List<CableRouteInfo>();

        [JsonProperty("summary")]
        public ElectricalConnectionsSummary Summary { get; set; }
    }

    public class ListElectricalConnectionsResult
    {
        [JsonProperty("room_id")]
        public string RoomId { get; set; }

        [JsonProperty("elements")]
        public List<ElectricalElementInfo> Elements { get; set; } = new List<ElectricalElementInfo>();

        [JsonProperty("unconnected_elements")]
        public List<string> UnconnectedElements { get; set; } = new List<string>();

        [JsonProperty("panels")]
        public List<PanelInfo> Panels { get; set; } = new List<PanelInfo>();

        [JsonProperty("cable_routes")]
        public List<CableRouteInfo> CableRoutes { get; set; } = new List<CableRouteInfo>();

        [JsonProperty("summary")]
        public ElectricalConnectionsSummary Summary { get; set; }

        [JsonProperty("success")]
        public bool Success { get; set; }

        [JsonProperty("message")]
        public string Message { get; set; }
    }
}