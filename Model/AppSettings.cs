//public class AppSettings
//{
//    public string ConnectionString { get; set; }

//    public string LogDirectory { get; set; }

//    public string OPCConnection { get; set; }

//    public string EvetNode { get; set; }

//    public string PingNode { get; set; }

//    public string PingDatatype { get; set; }

//    public string StatusNode { get; set; }

//    public string StatusNodeDatatype { get; set; }

//    public string PingTimer { get; set; }

//    public string PingTimerDatatype { get; set; }

//    public string StationId { get; set; }
//}

public class AppSettings
{
    public string ConnectionString { get; set; }
    public string LogDirectory { get; set; }

    public string OPCConnection { get; set; }

    public string PingDatatype { get; set; }
    public string StatusNodeDatatype { get; set; }
    public string PingTimerDatatype { get; set; }

    public List<StationConfig> Stations { get; set; }
}
public class StationConfig
{
    public int StationId { get; set; }

    public string EvetNode { get; set; }
    public string PingNode { get; set; }
    public string StatusNode { get; set; }
    public string PingTimer { get; set; }
}