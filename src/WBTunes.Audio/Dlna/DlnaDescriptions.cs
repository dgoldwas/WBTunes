using System.Globalization;
using System.Text;

namespace WBTunes.Audio.Dlna;

/// <summary>An icon the device description lists, served at /dlna/icon/&lt;size&gt;.&lt;png|jpg&gt;.</summary>
public sealed record DlnaIcon(int Size, string MimeType, byte[] Data)
{
    public string Path => $"/dlna/icon/{Size.ToString(CultureInfo.InvariantCulture)}.{(MimeType == "image/png" ? "png" : "jpg")}";
}

/// <summary>The UPnP device description and the three service descriptions.</summary>
static class DlnaDescriptions
{
    public const string DescriptionPath = "/dlna/description.xml";
    public const string ContentDirectoryPath = "/dlna/cd.xml", ConnectionManagerPath = "/dlna/cm.xml", RegistrarPath = "/dlna/msrr.xml";
    public const string ControlPrefix = "/dlna/control/", EventPrefix = "/dlna/event/";

    public static string Device(string friendlyName, Guid deviceId, string version, IReadOnlyList<DlnaIcon> icons)
    {
        var xml = new StringBuilder("<?xml version=\"1.0\" encoding=\"utf-8\"?>")
            .Append("<root xmlns=\"urn:schemas-upnp-org:device-1-0\" xmlns:dlna=\"urn:schemas-dlna-org:device-1-0\"><specVersion><major>1</major><minor>0</minor></specVersion><device>")
            .Append($"<deviceType>{Ssdp.DeviceType}</deviceType>")
            .Append("<dlna:X_DLNADOC>DMS-1.50</dlna:X_DLNADOC>")
            .Append($"<friendlyName>{DidlWriter.Escape(friendlyName)}</friendlyName>")
            .Append("<manufacturer>WarmButter</manufacturer><modelDescription>WBTunes music library</modelDescription><modelName>WBTunes</modelName>")
            .Append($"<modelNumber>{DidlWriter.Escape(version)}</modelNumber><serialNumber>{deviceId:N}</serialNumber>")
            .Append($"<UDN>{Ssdp.Udn(deviceId)}</UDN>");
        if (icons.Count > 0)
        {
            xml.Append("<iconList>");
            foreach (var icon in icons)
                xml.Append($"<icon><mimetype>{icon.MimeType}</mimetype><width>{icon.Size}</width><height>{icon.Size}</height><depth>24</depth><url>{icon.Path}</url></icon>");
            xml.Append("</iconList>");
        }
        xml.Append("<serviceList>");
        Service(xml, Ssdp.ContentDirectoryType, "urn:upnp-org:serviceId:ContentDirectory", ContentDirectoryPath, "cd");
        Service(xml, Ssdp.ConnectionManagerType, "urn:upnp-org:serviceId:ConnectionManager", ConnectionManagerPath, "cm");
        Service(xml, Ssdp.RegistrarType, "urn:microsoft.com:serviceId:X_MS_MediaReceiverRegistrar", RegistrarPath, "msrr");
        return xml.Append("</serviceList></device></root>").ToString();
    }

    static void Service(StringBuilder xml, string type, string id, string scpd, string name) =>
        xml.Append($"<service><serviceType>{type}</serviceType><serviceId>{id}</serviceId><SCPDURL>{scpd}</SCPDURL><controlURL>{ControlPrefix}{name}</controlURL><eventSubURL>{EventPrefix}{name}</eventSubURL></service>");

    public static readonly string ContentDirectory = Scpd(
        new[]
        {
            Action("Browse", In("ObjectID", "A_ARG_TYPE_ObjectID"), In("BrowseFlag", "A_ARG_TYPE_BrowseFlag"), In("Filter", "A_ARG_TYPE_Filter"),
                In("StartingIndex", "A_ARG_TYPE_Index"), In("RequestedCount", "A_ARG_TYPE_Count"), In("SortCriteria", "A_ARG_TYPE_SortCriteria"),
                Out("Result", "A_ARG_TYPE_Result"), Out("NumberReturned", "A_ARG_TYPE_Count"), Out("TotalMatches", "A_ARG_TYPE_Count"), Out("UpdateID", "A_ARG_TYPE_UpdateID")),
            Action("GetSearchCapabilities", Out("SearchCaps", "SearchCapabilities")),
            Action("GetSortCapabilities", Out("SortCaps", "SortCapabilities")),
            Action("GetSystemUpdateID", Out("Id", "SystemUpdateID")),
        },
        new[]
        {
            Variable("A_ARG_TYPE_ObjectID", "string"), Variable("A_ARG_TYPE_Result", "string"), Variable("A_ARG_TYPE_Filter", "string"), Variable("A_ARG_TYPE_SortCriteria", "string"),
            Variable("A_ARG_TYPE_Index", "ui4"), Variable("A_ARG_TYPE_Count", "ui4"), Variable("A_ARG_TYPE_UpdateID", "ui4"),
            Variable("A_ARG_TYPE_BrowseFlag", "string", "BrowseMetadata", "BrowseDirectChildren"),
            Variable("SearchCapabilities", "string"), Variable("SortCapabilities", "string"),
            Variable("SystemUpdateID", "ui4", events: true), Variable("ContainerUpdateIDs", "string", events: true),
        });

    public static readonly string ConnectionManager = Scpd(
        new[]
        {
            Action("GetProtocolInfo", Out("Source", "SourceProtocolInfo"), Out("Sink", "SinkProtocolInfo")),
            Action("GetCurrentConnectionIDs", Out("ConnectionIDs", "CurrentConnectionIDs")),
            Action("GetCurrentConnectionInfo", In("ConnectionID", "A_ARG_TYPE_ConnectionID"), Out("RcsID", "A_ARG_TYPE_RcsID"), Out("AVTransportID", "A_ARG_TYPE_AVTransportID"),
                Out("ProtocolInfo", "A_ARG_TYPE_ProtocolInfo"), Out("PeerConnectionManager", "A_ARG_TYPE_ConnectionManager"), Out("PeerConnectionID", "A_ARG_TYPE_ConnectionID"),
                Out("Direction", "A_ARG_TYPE_Direction"), Out("Status", "A_ARG_TYPE_ConnectionStatus")),
        },
        new[]
        {
            Variable("SourceProtocolInfo", "string", events: true), Variable("SinkProtocolInfo", "string", events: true), Variable("CurrentConnectionIDs", "string", events: true),
            Variable("A_ARG_TYPE_ConnectionStatus", "string", "OK", "ContentFormatMismatch", "InsufficientBandwidth", "UnreliableChannel", "Unknown"),
            Variable("A_ARG_TYPE_ConnectionManager", "string"), Variable("A_ARG_TYPE_Direction", "string", "Input", "Output"), Variable("A_ARG_TYPE_ProtocolInfo", "string"),
            Variable("A_ARG_TYPE_ConnectionID", "i4"), Variable("A_ARG_TYPE_AVTransportID", "i4"), Variable("A_ARG_TYPE_RcsID", "i4"),
        });

    public static readonly string Registrar = Scpd(
        new[]
        {
            Action("IsAuthorized", In("DeviceID", "A_ARG_TYPE_DeviceID"), Out("Result", "A_ARG_TYPE_Result")),
            Action("IsValidated", In("DeviceID", "A_ARG_TYPE_DeviceID"), Out("Result", "A_ARG_TYPE_Result")),
            Action("RegisterDevice", In("RegistrationReqMsg", "A_ARG_TYPE_RegistrationReqMsg"), Out("RegistrationRespMsg", "A_ARG_TYPE_RegistrationRespMsg")),
        },
        new[]
        {
            Variable("A_ARG_TYPE_DeviceID", "string"), Variable("A_ARG_TYPE_Result", "int"), Variable("A_ARG_TYPE_RegistrationReqMsg", "bin.base64"),
            Variable("A_ARG_TYPE_RegistrationRespMsg", "bin.base64"), Variable("AuthorizationGrantedUpdateID", "ui4", events: true),
            Variable("AuthorizationDeniedUpdateID", "ui4", events: true), Variable("ValidationSucceededUpdateID", "ui4", events: true), Variable("ValidationRevokedUpdateID", "ui4", events: true),
        });

    static string In(string name, string variable) => $"<argument><name>{name}</name><direction>in</direction><relatedStateVariable>{variable}</relatedStateVariable></argument>";
    static string Out(string name, string variable) => $"<argument><name>{name}</name><direction>out</direction><relatedStateVariable>{variable}</relatedStateVariable></argument>";
    static string Action(string name, params string[] arguments) => $"<action><name>{name}</name><argumentList>{string.Concat(arguments)}</argumentList></action>";
    static string Variable(string name, string type, params string[] allowed) => Variable(name, type, false, allowed);
    static string Variable(string name, string type, bool events, params string[] allowed) =>
        $"<stateVariable sendEvents=\"{(events ? "yes" : "no")}\"><name>{name}</name><dataType>{type}</dataType>" +
        (allowed.Length > 0 ? "<allowedValueList>" + string.Concat(allowed.Select(value => $"<allowedValue>{value}</allowedValue>")) + "</allowedValueList>" : "") + "</stateVariable>";
    static string Scpd(string[] actions, string[] variables) =>
        "<?xml version=\"1.0\" encoding=\"utf-8\"?><scpd xmlns=\"urn:schemas-upnp-org:service-1-0\"><specVersion><major>1</major><minor>0</minor></specVersion>" +
        $"<actionList>{string.Concat(actions)}</actionList><serviceStateTable>{string.Concat(variables)}</serviceStateTable></scpd>";
}
