using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.DB.Electrical;
using Autodesk.Revit.UI;
using RevitMCPCommandSet.Models.DataExtraction;
using RevitMCPSDK.API.Interfaces;
using System.Collections.Generic;

namespace RevitMCPCommandSet.Services.DataExtraction
{
    public class ListElectricalConnectionsEventHandler : IExternalEventHandler, IWaitableExternalEventHandler
    {
        private string _roomIdStr;
        private bool _includeInfrastructure;
        private readonly ManualResetEvent _resetEvent = new ManualResetEvent(false);

        public ListElectricalConnectionsResult ResultInfo { get; private set; }
        public bool TaskCompleted { get; private set; }

        public void SetParameters(string roomIdStr, bool includeInfrastructure)
        {
            _roomIdStr = roomIdStr;
            _includeInfrastructure = includeInfrastructure;
            TaskCompleted = false;
            _resetEvent.Reset();
        }

        public bool WaitForCompletion(int timeoutMilliseconds = 30000)
        {
            return _resetEvent.WaitOne(timeoutMilliseconds);
        }

        private long? ParseRoomId(string roomIdStr)
        {
            if (string.IsNullOrEmpty(roomIdStr))
                return null;

            if (roomIdStr.StartsWith("Rm_"))
            {
                var idPart = roomIdStr.Substring(3);
                if (long.TryParse(idPart, out long id))
                    return id;
            }

            if (long.TryParse(roomIdStr, out long directId))
                return directId;

            return null;
        }

        private Room GetRoomFromId(Document doc, string roomIdStr)
        {
            var roomIdLong = ParseRoomId(roomIdStr);
            if (!roomIdLong.HasValue)
                return null;
            return doc.GetElement(new ElementId(roomIdLong.Value)) as Room;
        }

        private BoundingBoxIntersectsFilter CreateRoomFilter(Document doc, string roomIdStr)
        {
            var room = GetRoomFromId(doc, roomIdStr);
            if (room == null)
                return null;

            var boundingBox = room.get_BoundingBox(null);
            if (boundingBox == null)
                return null;

            var outline = new Outline(boundingBox.Min, boundingBox.Max);
            return new BoundingBoxIntersectsFilter(outline);
        }

        private ElementMulticategoryFilter CreateElectricalCategoryFilter()
        {
            var electricalCategories = new List<BuiltInCategory>
            {
                BuiltInCategory.OST_LightingDevices,
                BuiltInCategory.OST_LightingFixtures,
                BuiltInCategory.OST_ElectricalFixtures,
                BuiltInCategory.OST_ElectricalEquipment
            };

            return new ElementMulticategoryFilter(electricalCategories);
        }

        private ElementMulticategoryFilter CreateInfrastructureCategoryFilter()
        {
            var infrastructureCategories = new List<BuiltInCategory>
            {
                BuiltInCategory.OST_CableTray,
                BuiltInCategory.OST_Conduit
            };

            return new ElementMulticategoryFilter(infrastructureCategories);
        }

        private string GetElementTypeName(Element element)
        {
            var categoryName = element.Category?.Name ?? "";

            if (categoryName.Contains("Lighting") && categoryName.Contains("Device"))
                return "Switch";
            if (categoryName.Contains("Lighting") && categoryName.Contains("Fixture"))
                return "Lamp";
            if (categoryName.Contains("Electrical") && categoryName.Contains("Fixture"))
                return "Outlet";
            if (categoryName.Contains("Panel") || categoryName.Contains("Distribution"))
                return "Panel";

            return categoryName;
        }

        private CoordinatesCm GetElementCoordinates(Element element)
        {
            var location = element.Location;
            double x = 0, y = 0, z = 0;

            if (location is LocationPoint locPoint)
            {
                var point = locPoint.Point;
                x = point.X * 30.48;
                y = point.Y * 30.48;
                z = point.Z * 30.48;
            }
            else if (location is LocationCurve locCurve)
            {
                var curve = locCurve.Curve;
                if (curve != null)
                {
                    var center = curve.Evaluate(0.5, true);
                    x = center.X * 30.48;
                    y = center.Y * 30.48;
                    z = center.Z * 30.48;
                }
            }

            return new CoordinatesCm { X = Math.Round(x, 1), Y = Math.Round(y, 1), Z = Math.Round(z, 1) };
        }

        private List<string> GetElementCircuits(Element element)
        {
            var circuits = new List<string>();

            if (element is FamilyInstance familyInstance)
            {
                var mepModel = familyInstance.MEPModel;
                if (mepModel != null)
                {
                    try
                    {
                        var electricalSystems = mepModel.GetElectricalSystems();
                        foreach (var sys in electricalSystems)
                        {
                            if (!string.IsNullOrEmpty(sys.Name))
                                circuits.Add(sys.Name);
                        }
                    }
                    catch { }
                }
            }

            return circuits;
        }

        private Dictionary<string, List<string>> BuildCircuitElementMap(Document doc, IEnumerable<ElectricalElementInfo> elements)
        {
            var circuitToElements = new Dictionary<string, List<string>>();

            foreach (var element in elements)
            {
                if (element.Circuits != null && element.Circuits.Count > 0)
                {
                    foreach (var circuitName in element.Circuits)
                    {
                        if (!circuitToElements.ContainsKey(circuitName))
                            circuitToElements[circuitName] = new List<string>();
                        circuitToElements[circuitName].Add(element.Id);
                    }
                }
            }

            return circuitToElements;
        }

        private void BuildElementConnections(List<ElectricalElementInfo> elements, Dictionary<string, List<string>> circuitToElements)
        {
            var elementById = new Dictionary<string, ElectricalElementInfo>();
            foreach (var elem in elements)
                elementById[elem.Id] = elem;

            foreach (var kvp in circuitToElements)
            {
                var connectedIds = kvp.Value;
                if (connectedIds.Count > 1)
                {
                    foreach (var id in connectedIds)
                    {
                        if (elementById.ContainsKey(id))
                        {
                            foreach (var otherId in connectedIds)
                            {
                                if (otherId != id && !elementById[id].ConnectedTo.Contains(otherId))
                                    elementById[id].ConnectedTo.Add(otherId);
                            }
                        }
                    }
                }
            }
        }

        private List<PanelInfo> GetPanelsWithCircuits(Document doc, BoundingBoxIntersectsFilter roomFilter)
        {
            var panels = new List<PanelInfo>();

            ElementCategoryFilter panelCategoryFilter = new ElementCategoryFilter(BuiltInCategory.OST_ElectricalEquipment);

            FilteredElementCollector panelCollector;
            if (roomFilter != null)
            {
                panelCollector = new FilteredElementCollector(doc)
                    .WherePasses(roomFilter)
                    .WherePasses(panelCategoryFilter);
            }
            else
            {
                panelCollector = new FilteredElementCollector(doc)
                    .WherePasses(panelCategoryFilter);
            }

            var allPanels = panelCollector.OfClass(typeof(FamilyInstance)).Cast<FamilyInstance>();

            foreach (var panel in allPanels)
            {
                if (panel.Category == null || !panel.Category.Name.Contains("Panel") && !panel.Category.Name.Contains("Distribution"))
                    continue;

                var circuits = new List<CircuitInfo>();
                var mepModel = panel.MEPModel;

                if (mepModel != null)
                {
                    try
                    {
                        var electricalSystems = mepModel.GetElectricalSystems();
                        foreach (var sys in electricalSystems)
                        {
                            var connectedIds = new List<string>();
                            foreach (var elemId in sys.Elements)
                            {
                                var elem = doc.GetElement(new ElementId((long)elemId));
                                if (elem != null && !string.IsNullOrEmpty(elem.UniqueId))
                                    connectedIds.Add(elem.UniqueId);
                            }

                            circuits.Add(new CircuitInfo
                            {
                                Id = sys.UniqueId,
                                Name = sys.Name ?? $"Circuit {sys.Id}",
                                ConnectedElementIds = connectedIds
                            });
                        }
                    }
                    catch { }
                }

                panels.Add(new PanelInfo
                {
                    Id = panel.UniqueId,
                    Name = panel.Name ?? "Unnamed Panel",
                    FamilyName = panel.get_Parameter(BuiltInParameter.ELEM_FAMILY_PARAM)?.AsString() ?? "",
                    Voltage = 230,
                    Circuits = circuits
                });
            }

            return panels;
        }

        private List<CableRouteInfo> GetCableRoutes(Document doc, BoundingBoxIntersectsFilter roomFilter)
        {
            var routes = new List<CableRouteInfo>();

            ElementCategoryFilter cableTrayFilter = new ElementCategoryFilter(BuiltInCategory.OST_CableTray);
            FilteredElementCollector trayCollector;
            if (roomFilter != null)
            {
                trayCollector = new FilteredElementCollector(doc).WherePasses(roomFilter).WherePasses(cableTrayFilter);
            }
            else
            {
                trayCollector = new FilteredElementCollector(doc).WherePasses(cableTrayFilter);
            }

            foreach (var tray in trayCollector.OfClass(typeof(CableTray)))
            {
                var location = tray.Location as LocationCurve;
                if (location?.Curve != null)
                {
                    var curve = location.Curve;
                    routes.Add(new CableRouteInfo
                    {
                        Id = tray.UniqueId,
                        Category = "Cable Tray",
                        FamilyName = tray.get_Parameter(BuiltInParameter.ELEM_FAMILY_PARAM)?.AsString() ?? "",
                        StartPointCm = new CoordinatesCm
                        {
                            X = Math.Round(curve.GetEndPoint(0).X * 30.48, 1),
                            Y = Math.Round(curve.GetEndPoint(0).Y * 30.48, 1),
                            Z = Math.Round(curve.GetEndPoint(0).Z * 30.48, 1)
                        },
                        EndPointCm = new CoordinatesCm
                        {
                            X = Math.Round(curve.GetEndPoint(1).X * 30.48, 1),
                            Y = Math.Round(curve.GetEndPoint(1).Y * 30.48, 1),
                            Z = Math.Round(curve.GetEndPoint(1).Z * 30.48, 1)
                        }
                    });
                }
            }

            ElementCategoryFilter conduitFilter = new ElementCategoryFilter(BuiltInCategory.OST_Conduit);
            FilteredElementCollector conduitCollector;
            if (roomFilter != null)
            {
                conduitCollector = new FilteredElementCollector(doc).WherePasses(roomFilter).WherePasses(conduitFilter);
            }
            else
            {
                conduitCollector = new FilteredElementCollector(doc).WherePasses(conduitFilter);
            }

            foreach (var conduit in conduitCollector.OfClass(typeof(Conduit)))
            {
                var location = conduit.Location as LocationCurve;
                if (location?.Curve != null)
                {
                    var curve = location.Curve;
                    routes.Add(new CableRouteInfo
                    {
                        Id = conduit.UniqueId,
                        Category = "Conduit",
                        FamilyName = conduit.get_Parameter(BuiltInParameter.ELEM_FAMILY_PARAM)?.AsString() ?? "",
                        StartPointCm = new CoordinatesCm
                        {
                            X = Math.Round(curve.GetEndPoint(0).X * 30.48, 1),
                            Y = Math.Round(curve.GetEndPoint(0).Y * 30.48, 1),
                            Z = Math.Round(curve.GetEndPoint(0).Z * 30.48, 1)
                        },
                        EndPointCm = new CoordinatesCm
                        {
                            X = Math.Round(curve.GetEndPoint(1).X * 30.48, 1),
                            Y = Math.Round(curve.GetEndPoint(1).Y * 30.48, 1),
                            Z = Math.Round(curve.GetEndPoint(1).Z * 30.48, 1)
                        }
                    });
                }
            }

            return routes;
        }

        public void Execute(UIApplication app)
        {
            try
            {
                var doc = app.ActiveUIDocument.Document;

                BoundingBoxIntersectsFilter roomFilter = null;
                if (!string.IsNullOrEmpty(_roomIdStr))
                {
                    roomFilter = CreateRoomFilter(doc, _roomIdStr);
                    if (roomFilter == null)
                    {
                        ResultInfo = new ListElectricalConnectionsResult
                        {
                            Success = false,
                            Message = $"Room with ID {_roomIdStr} not found or has no bounding box"
                        };
                        return;
                    }
                }

                var categoryFilter = CreateElectricalCategoryFilter();
                var elementCollector = roomFilter != null
                    ? new FilteredElementCollector(doc).WherePasses(roomFilter).WherePasses(categoryFilter)
                    : new FilteredElementCollector(doc).WherePasses(categoryFilter);

                var allElements = elementCollector.WhereElementIsNotElementType().ToElements();

                var elements = new List<ElectricalElementInfo>();
                var unconnectedElements = new List<string>();
                int switchCount = 0, lampCount = 0, outletCount = 0;

                foreach (var element in allElements)
                {
                    if (!(element is FamilyInstance))
                        continue;

                    var familyInstance = element as FamilyInstance;
                    var mepModel = familyInstance.MEPModel;
                    if (mepModel == null || mepModel.GetElectricalSystems() == null)
                        continue;

                    var circuits = GetElementCircuits(element);
                    var elemType = GetElementTypeName(element);

                    var elemInfo = new ElectricalElementInfo
                    {
                        Id = element.UniqueId,
                        ElementType = elemType,
                        FamilyName = element.get_Parameter(BuiltInParameter.ELEM_FAMILY_PARAM)?.AsString() ?? "",
                        TypeName = element.get_Parameter(BuiltInParameter.ELEM_TYPE_PARAM)?.AsString() ?? "",
                        LocationCm = GetElementCoordinates(element),
                        Circuits = circuits
                    };

                    elements.Add(elemInfo);

                    if (circuits.Count == 0)
                        unconnectedElements.Add(element.UniqueId);

                    switch (elemType)
                    {
                        case "Switch": switchCount++; break;
                        case "Lamp": lampCount++; break;
                        case "Outlet": outletCount++; break;
                    }
                }

                var circuitToElements = BuildCircuitElementMap(doc, elements);
                BuildElementConnections(elements, circuitToElements);

                var panels = GetPanelsWithCircuits(doc, roomFilter);
                var cableRoutes = _includeInfrastructure ? GetCableRoutes(doc, roomFilter) : new List<CableRouteInfo>();

                ResultInfo = new ListElectricalConnectionsResult
                {
                    Success = true,
                    Message = $"Found {elements.Count} electrical elements",
                    RoomId = string.IsNullOrEmpty(_roomIdStr) ? "Project" : _roomIdStr,
                    Elements = elements,
                    UnconnectedElements = unconnectedElements,
                    Panels = panels,
                    CableRoutes = cableRoutes,
                    Summary = new ElectricalConnectionsSummary
                    {
                        TotalSwitches = switchCount,
                        TotalLamps = lampCount,
                        TotalOutlets = outletCount,
                        UnconnectedCount = unconnectedElements.Count
                    }
                };
            }
            catch (Exception ex)
            {
                ResultInfo = new ListElectricalConnectionsResult
                {
                    Success = false,
                    Message = $"Error listing electrical connections: {ex.Message}"
                };
            }
            finally
            {
                TaskCompleted = true;
                _resetEvent.Set();
            }
        }

        public string GetName()
        {
            return "List Electrical Connections";
        }
    }
}