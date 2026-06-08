using Hiemdall_bridge.Interface;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using System.Data;
using System.Diagnostics;
using System.Management;
using System.Net;
using System.ServiceProcess;
using System.Threading;
using System.Threading.Channels;
using System.Xml.Linq;
using WorkerService1.Interface;
using WorkerService1.Models;


namespace WorkerService1
{
    public class Worker : BackgroundService
    {

        private readonly IBusinessLayer _bl;
        private readonly IOpcClient _opc;
        private readonly ITcpClient _tcp;
        private readonly AppSettings _settings;
        public string? Equipment = "";
        public string? IPAddress = "";
        private int MSGIDCommnad = 1;
        public int port = 0;
        public int Timercount = 0;
        public int maxrecord = 100;
        private System.Timers.Timer _dbCleanupTimer;
        private readonly Channel<string> _tcpMessageChannel =
        Channel.CreateBounded<string>(new BoundedChannelOptions(2000)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait
        });
        private CancellationTokenSource _tcpProcessorCts;
        private Task _tcpProcessorTask;
        private readonly SemaphoreSlim _pingLock = new SemaphoreSlim(1, 1);
        public int MSGIDTimer { get; set; } = 1;
        private List<TagModel> tags;
        private bool _opcconnection = false;
        private System.Timers.Timer _timer;
        private  int _stationId=0;

      
        private StationConfig _station;
        public Worker(IOpcClient opc, ITcpClient tcp, IBusinessLayer bl, IOptions<AppSettings> settings)
        {
            _bl = bl;
            _tcp = tcp;
            _opc = opc;
            _settings = settings.Value;

            //_stationId =Convert.ToInt32( GetStationId()); 

        }
        
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {          

            try
            {
                LoadStation();
                MESconfdatabinding();
                _opc.SetStationId(_stationId);
                _opc.OnCommandReceived += Opc_OnCommandReceived;
                _opc.OnConnectionChange += ConnectionChange;
                _tcp.OnMessageReceived += Tcp_OnMessageReceived;
                _tcp.OnDisconnected += Tcp_OnDisconnected;
                _tcp.OnReconnected += Tcp_OnReconnected;
                if (string.IsNullOrEmpty(_settings.OPCConnection) || string.IsNullOrEmpty(_station.EvetNode))
                {
                    _bl.InsertApplicationLog($"Station{_stationId}", "OPC URL is empty. Please check App.config.", DateTime.Now);

                    return;
                }
                await _opc.ConnectAsync(_settings.OPCConnection, _station.EvetNode);

                string ip = IPAddress.Trim();
                int Port = port;
                if (string.IsNullOrEmpty(ip) || Port == 0)
                {
                    _bl.InsertApplicationLog($"Station{_stationId}", "Invalid IP Address and Port", DateTime.Now);
                    return;
                }
                await _tcp.ConnectAsync(ip, Convert.ToInt32(Port));
                StartTcpProcessor();
                StartSendTimer();
                StartDatabaseCleanup();
                _bl.InsertApplicationLog($"Station{_stationId}", $"Service Started ", DateTime.Now);
            }
            catch (Exception ex)
            {

                _bl.InsertApplicationLog($"Station{_stationId}", "Initialize Method : Need To Restart" + ex.Message, DateTime.Now);
            }

        }

       
          private void LoadStation()
        {
            // var serviceName = AppDomain.CurrentDomain.FriendlyName;
            var serviceName = GetServiceName();
            _stationId = int.Parse(new string(serviceName.Where(char.IsDigit).ToArray()));
            _bl.InsertApplicationLog($"Station{_stationId}", $"Station Id found when service start{serviceName}", DateTime.Now);
            _station = _settings.Stations.FirstOrDefault(x => x.StationId == _stationId);

            if (_station == null)
                _bl.InsertApplicationLog($"Station{_stationId}","Station config not found", DateTime.Now);
        }
        private string GetServiceName()
        {
            int pid = Process.GetCurrentProcess().Id;

            using var searcher = new ManagementObjectSearcher($"SELECT Name FROM Win32_Service WHERE ProcessId = {pid}");

            foreach (ManagementObject obj in searcher.Get())
            {
                return obj["Name"]?.ToString();
            }

            return string.Empty;
        }

        private void MESconfdatabinding()
        {
            try
            {                
                DataTable dt = _bl.GetConfugurationValues(_stationId);
                if (dt != null && dt.Rows.Count > 0)
                {
                    Equipment = dt.Rows[0]["StationName"].ToString().Trim();
                    IPAddress = dt.Rows[0]["IpAddress"].ToString().Trim();
                    port = Convert.ToInt32(dt.Rows[0]["PortNO"].ToString());
                    maxrecord = Convert.ToInt32(dt.Rows[0]["RecordDisplay"].ToString());
                    Timercount = Convert.ToInt32(dt.Rows[0]["TimerTime"].ToString());
                }
                maxrecord = maxrecord > 100 ? 100 : maxrecord;
                Timercount = Timercount <= 0 ? 10 : Timercount;
            }
            catch (Exception ex)
            {
                _bl.InsertApplicationLog($"Station{_stationId}", "Error in MESconfdatabinding " + ex.Message, DateTime.Now);
            }
        }
        #region Logic: Timer & TCP Communication
        private void StartSendTimer()
        {
            try
            {
                if (_timer != null)
                {
                    _timer.Stop();
                    _timer.Dispose();
                    _timer = null;
                }

                _timer = new System.Timers.Timer();
                _timer.Interval = TimeSpan.FromSeconds(Timercount).TotalMilliseconds;

                _timer.Elapsed += async (s, e) =>
                {
                    await Timer_Tick();
                };

                _timer.AutoReset = true;
                _timer.Start();

                _bl.InsertApplicationLog($"Station{_stationId}", $"PING Timer Started : {Timercount} Seconds", DateTime.Now);
            }
            catch (Exception ex)
            {
                _bl.InsertApplicationLog($"Station{_stationId}", "StartSendTimer Method: " + ex.Message, DateTime.Now);
            }
        }
        private async Task Timer_Tick()
        {
            // Prevent overlapping execution
            if (!await _pingLock.WaitAsync(0))
                return;

            try
            {
                if (!_tcp.IsConnected)
                    return;

                if (string.IsNullOrWhiteSpace(Equipment))
                {
                    _bl.InsertApplicationLog($"Station{_stationId}", "Equipment ID Not Found", DateTime.Now);
                    return;
                }

                string timestamp =
                    DateTime.Now.ToString("yyyyMMddHHmmss");

                string count = MSGIDTimer.ToString();

                string dynamicMessage =
                    $"PING,{Equipment},{count},{timestamp}";

                MSGIDTimer++;
                MSGIDTimer = MSGIDTimer >= 1000 ? 1 : MSGIDTimer;

                await _tcp.SendAsync(dynamicMessage);

                _bl.insertPingData("Machine to MES", dynamicMessage, _stationId);
            }
            catch (Exception ex)
            {
                _bl.InsertApplicationLog($"Station{_stationId}", "Timer Ping send failed: " + ex.Message, DateTime.Now);
            }
            finally
            {
                _pingLock.Release();
            }
        }
        private void Tcp_OnDisconnected()
        {
            _bl.updateconnectionStatus("PLC", 0, _stationId);
        }

        private void Tcp_OnReconnected()
        {
            _bl.updateconnectionStatus("PLC", 1, _stationId);
        }
        private void Tcp_OnMessageReceived(string message)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(message))
                    return;

                // Remove control characters
                message = new string(message
                    .Where(c => !char.IsControl(c) || c == '\r' || c == '\n' || c == '\t')
                    .ToArray())
                    .Trim();

                // 🔥 HANDLE PING SEPARATELY (DO NOT QUEUE)
                if (message.Contains("PING"))
                {
                    _ = Task.Run(() => HandlePingAsync(message)); // fire & forget
                    return;
                }

                // ✅ ONLY IMPORTANT MESSAGES GO TO QUEUE
                // Push message into async queue
                _ = _tcpMessageChannel.Writer.WriteAsync(message);
            }
            catch (Exception ex)
            {
                _bl.InsertApplicationLog($"Station{_stationId}", "Tcp_OnMessageReceived Error: " + ex.Message, DateTime.Now);
            }
        }
        private async Task HandlePingAsync(string message)
        {
            try
            {
                if (!_opcconnection)
                    return;

                var ackValue = ConvertToDataType("True", _settings.PingDatatype);
                var timerValue = ConvertToDataType(Timercount.ToString(), _settings.PingTimerDatatype);

                await _opc.WriteValuesCollection(new Dictionary<string, object>
        {
            { _station.PingNode, ackValue },
            { _station.PingTimer, timerValue }
        });

                _bl.insertPingData("MES to Machine ", message, _stationId);
            }
            catch (Exception ex)
            {
                _bl.InsertApplicationLog($"Station{_stationId}", "HandlePingAsync Error: " + ex.Message, DateTime.Now);
            }
        }
        private async Task HandleTcpMessageAsync(string message)
        {
            try
            {
                if (!_opcconnection)
                {
                    _bl.InsertApplicationLog($"Station{_stationId}", $"OPC is not connected and message is {message}", DateTime.Now);
                    return;
                }

                // -----------------------
                // Handle ACK (No XML)
                // -----------------------
                if (message.Contains("ACK") && !message.Contains("<"))
                {
                    var ackValue = ConvertToDataType("ACK", _settings.StatusNodeDatatype);

                    bool write = await _opc.WriteValuesCollection(new Dictionary<string, object>
            {
                {_station.StatusNode, ackValue }
            });

                    if (write)
                    {

                        _bl.InsertMessageValues("MES to Machine", message, _stationId);
                    }
                    else
                    {
                        _bl.InsertApplicationLog($"Station{_stationId}", "Status OPC write failed.  " + message, DateTime.Now);
                    }

                    return;
                }

                // -----------------------
                // Handle XML Response
                // -----------------------
                int start = message.IndexOf("<");
                int end = message.LastIndexOf(">");

                if (start < 0 || end <= start)
                    return;

                string xml = message.Substring(start, end - start + 1);

                XElement elem = XElement.Parse(xml);

                bool isError = elem.Name.LocalName.Equals("Error", StringComparison.OrdinalIgnoreCase);
                if (tags == null || tags.Count == 0)
                    return;
                var relevantTags = tags
                    .Where(t => t.CommandType == "Response" &&
                               (isError
                                   ? t.CommandName.Equals("Error", StringComparison.OrdinalIgnoreCase)
                                   : !t.CommandName.Equals("Error", StringComparison.OrdinalIgnoreCase)))
                    .ToList();

                Dictionary<string, object> writeValues = new();

                foreach (var attr in elem.Attributes())
                {
                    if (attr.Name.LocalName.Equals("tokens", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var tag = relevantTags.FirstOrDefault(t =>
                        t.ParamName.Equals(attr.Name.LocalName, StringComparison.OrdinalIgnoreCase));

                    if (tag == null)
                    {
                        _bl.InsertApplicationLog($"Station{_stationId}", $"Tag not found for parameter when write {attr.Name}  ; Command name: {attr.Parent.Name.ToString()}", DateTime.Now); 
                        continue;
                    }

                    object converted = ConvertToDataType(attr.Value, tag.DataType);
                    writeValues[tag.NodeID] = converted;
                }

                if (writeValues.Count > 0)
                {
                    bool result = await _opc.WriteValuesCollection(writeValues);

                    if (!result)
                    {

                        _bl.InsertApplicationLog($"Station{_stationId}", $"Parameter OPC write failed for message {message}", DateTime.Now);
                        return;
                    }
                }
                else
                {
                    _bl.InsertApplicationLog($"Station{_stationId}", "No parameters to write for this message.", DateTime.Now);
                }

                string statusCode = isError ? "Error" : "ACK";

                var statusValue = ConvertToDataType(statusCode, _settings.StatusNodeDatatype);

                bool statusResult = await _opc.WriteValuesCollection(new Dictionary<string, object>
        {
            { _station.StatusNode, statusValue }
        });

                if (statusResult)
                {

                    _bl.InsertMessageValues("MES to Machine", message, _stationId);
                }
                else
                {
                    _bl.InsertApplicationLog($"Station{_stationId}", "Status OPC write failed.  " + message, DateTime.Now);
                }
            }
            catch (Exception ex)
            {
                _bl.InsertApplicationLog($"Station{_stationId}", "HandleTcpMessageAsync Error: " + ex.Message, DateTime.Now);
            }

        }

        private void StartTcpProcessor()
        {
            if (_tcpProcessorTask != null && !_tcpProcessorTask.IsCompleted)
                return;

            _tcpProcessorCts = new CancellationTokenSource();

            _tcpProcessorTask = Task.Run(() =>
                ProcessTcpMessagesAsync(_tcpProcessorCts.Token));
        }
        private async Task ProcessTcpMessagesAsync(CancellationToken token)
        {
            try
            {
                await foreach (var message in _tcpMessageChannel.Reader.ReadAllAsync(token))
                {
                    await HandleTcpMessageAsync(message);
                }
            }
            catch (OperationCanceledException)
            {
                _bl.InsertApplicationLog($"Station{_stationId}", "TCP processor stopped.", DateTime.Now);
            }
            catch (Exception ex)
            {
                _bl.InsertApplicationLog($"Station{_stationId}", "ProcessTcpMessagesAsync Error: " + ex.Message, DateTime.Now);
            }
        }
        private object ConvertToDataType(string value, string dataType)
        {
            string cleanValue = value?.Trim() ?? "";

            switch (dataType?.ToUpper()) // Using Upper to match your list
            {
                case "BOOL":
                    return cleanValue == "1" || cleanValue.Equals("true", StringComparison.OrdinalIgnoreCase);

                case "WORD": // 16-bit Unsigned Integer
                    return ushort.TryParse(cleanValue, out ushort u16) ? u16 : (ushort)0;

                case "INT": // 16-bit Signed Integer
                    return short.TryParse(cleanValue, out short s16) ? s16 : (short)0;

                case "DWORD": // 32-bit Unsigned Integer
                    return uint.TryParse(cleanValue, out uint u32) ? u32 : (uint)0;

                case "DINT": // 32-bit Signed Integer
                    return int.TryParse(cleanValue, out int i32) ? i32 : 0;

                case "REAL": // 32-bit Floating Point
                    return float.TryParse(cleanValue, out float f32) ? f32 : 0f;

                case "LREAL": // 64-bit Floating Point
                    return double.TryParse(cleanValue, out double d64) ? d64 : 0.0;

                case "STRING":
                    return cleanValue;

                case "CHAR":
                    return cleanValue.Length > 0 ? cleanValue[0] : '\0';

                case "DATE_AND_TIME":
                    return DateTime.TryParse(cleanValue, out DateTime dt) ? dt : DateTime.MinValue;

                default:
                    return cleanValue;
            }
        }
        #endregion

        #region Logic: OPC UA & Commands
        private void Opc_OnCommandReceived(object commandID)
        {
            _ = ProcessOpcCommandAsync(commandID);
        }
        private async Task ProcessOpcCommandAsync(object commandID)
        {

            try
            {
                if (string.IsNullOrEmpty(commandID.ToString()) || string.IsNullOrWhiteSpace(Equipment))
                    return;
                string dynamicMessage = "";
                tags = new List<TagModel>();
                // Assuming _db.FetchDataTable is your method to get data from SQL
                DataTable dt = _bl.GetAllCommandWithParameter(Convert.ToInt32(commandID), _stationId);
                if (dt.Rows.Count == 0)
                {
                    _bl.InsertApplicationLog($"Station{_stationId}", "Command not found", DateTime.Now);
                    return;
                }

                string TiSt = DateTime.Now.ToString("yyyyMMddHHmmss");
                string count = MSGIDCommnad.ToString();
                string EQP = Equipment.Trim();

                var actionRow = dt.AsEnumerable().FirstOrDefault(r => !r["CommandName"].ToString().Equals("Error", StringComparison.OrdinalIgnoreCase));
                if (actionRow == null)
                {
                    _bl.InsertApplicationLog($"Station{_stationId}", "Command not found", DateTime.Now);
                    return;

                }
                string? commandName = actionRow != null ? actionRow["CommandName"].ToString() : "";
                string? rootElement = actionRow != null ? actionRow["RootElement"].ToString() : "";
                if (string.IsNullOrEmpty(EQP) || string.IsNullOrEmpty(commandName))
                {
                    _bl.InsertApplicationLog($"Station{_stationId}", $"{EQP} or {commandName} is not found", DateTime.Now);
                    return;
                }
                foreach (DataRow row in dt.Rows)
                {
                    tags.Add(new TagModel
                    {
                        Id = Convert.ToInt32(row["Id"]),
                        CommandName = row["CommandName"].ToString() ?? "",
                        CommandType = row["CommandType"].ToString() ?? "",
                        ParamName = row["ParamName"].ToString() ?? "",
                        DataType = row["DataType"].ToString() ?? "",
                        NodeID = row["NodeID"].ToString() ?? "",
                        IsActive = Convert.ToBoolean(row["IsActive"])
                    });
                }
                if (!string.IsNullOrEmpty(rootElement) && tags.Count > 0)
                {
                    List<string> requestNodeIds = tags.Where(x => x.CommandType == "Request" && x.CommandName != "Error").Select(x => x.NodeID).ToList();

                    if (requestNodeIds.Any(string.IsNullOrWhiteSpace))
                    {
                        _bl.InsertApplicationLog($"Station{_stationId}", $"One or more tags have null or empty NodeIDs. Command: {commandName}", DateTime.Now);
                        return;
                    }

                    if (requestNodeIds.Count > 0)
                    {
                        Dictionary<string, object> response = await _opc.ReadValuesCollection(requestNodeIds);

                        if (response == null)
                        {
                            _bl.InsertApplicationLog($"Station{_stationId}",
                                $"OPC Read failed (Server not connected or invalid node). " +
                                $"Command: {commandName}. NodeIDs: {string.Join(", ", requestNodeIds)}",
                                DateTime.Now);  

                            return;
                        }

                        // NodeIDs not returned by OPC
                        var missingNodeIds = requestNodeIds
                            .Where(id => !response.ContainsKey(id))
                            .ToList();

                        // NodeIDs returned but value is null
                        var nullNodeIds = response
                            .Where(x => x.Value == null)
                            .Select(x => x.Key)
                            .ToList();

                        if (missingNodeIds.Any() || nullNodeIds.Any())
                        {
                            _bl.InsertApplicationLog($"Station{_stationId}",
                                $"OPC issue detected. Command: {commandName}, " +
                                $"Missing NodeIDs: {string.Join(", ", missingNodeIds)}. " +
                                $"Null NodeIDs: {string.Join(", ", nullNodeIds)}",DateTime.Now);

                            return;
                        }

                        // Count parameters first
                        int parameterCount = tags.Count(t => response.ContainsKey(t.NodeID));

                        // Create XML
                        XElement xml = new XElement(rootElement);

                        // 🔥 Add token FIRST
                        xml.Add(new XAttribute("tokens", parameterCount + 1));
                        // 4. Assign the results back to each specific Tag object
                        foreach (var tag in tags.Where(t => response.ContainsKey(t.NodeID)))
                        {
                            xml.SetAttributeValue(tag.ParamName, response[tag.NodeID]);
                        }

                        dynamicMessage = $"{commandName},{EQP},{count},{TiSt},{xml}";
                    }
                    else
                    {
                        dynamicMessage = $"{commandName},{EQP},{count},{TiSt}";
                    }
                }
                else
                {
                    dynamicMessage = $"{commandName},{EQP},{count},{TiSt}";
                }
                ;
                _bl.InsertMessageValues("Machine to MES", dynamicMessage, _stationId);
                MSGIDCommnad++;
                MSGIDCommnad = MSGIDCommnad >= 1000 ? 1 : MSGIDCommnad;

                await _tcp.SendAsync(dynamicMessage);


            }
            catch (Exception ex)
            {
                _bl.InsertApplicationLog($"Station{_stationId}", "Opc_OnCommandReceived Method: " + ex.Message, DateTime.Now);
            }

        }

        private void ConnectionChange(bool obj)
        {
            _opcconnection = obj;
            if (obj)
            {
                _bl.updateconnectionStatus("OPC", 1, _stationId);
            }
            else
            {
                _bl.updateconnectionStatus("OPC", 0, _stationId);
            }
        }
        #endregion

        private void StartDatabaseCleanup()
        {
            _dbCleanupTimer = new System.Timers.Timer();

            _dbCleanupTimer.Interval = TimeSpan.FromHours(24).TotalMilliseconds;

            _dbCleanupTimer.Elapsed += (s, e) =>
            {
                try
                {
                    int deleted = _bl.DeleteOldMessageLogs(_stationId);
                    _bl.InsertApplicationLog($"Station{_stationId}", $"Cleanup job deleted {deleted} records.", DateTime.Now);
                }
                catch (Exception ex)
                {
                    _bl.InsertApplicationLog($"Station{_stationId}", "Cleanup job error: " + ex.Message, DateTime.Now);
                }
            };

            _dbCleanupTimer.AutoReset = true;
            _dbCleanupTimer.Start();
            // ⭐ Run once immediately
            try
            {
                int deleted = _bl.DeleteOldMessageLogs(_stationId);
                _bl.InsertApplicationLog($"Station{_stationId}", $"Startup cleanup deleted {deleted} records.", DateTime.Now);
            }
            catch (Exception ex)
            {
                _bl.InsertApplicationLog($"Station{_stationId}", "Startup cleanup error: " + ex.Message, DateTime.Now);
            }
        }
        public override async Task StopAsync(CancellationToken cancellationToken)
        {
            try
            {
                _bl.InsertApplicationLog($"Station{_stationId}", "Service stopping...", DateTime.Now);

                // -------------------------------
                // Stop timers
                // -------------------------------
                if (_timer != null)
                {
                    _timer.Stop();
                    _timer.Dispose();
                    _timer = null;
                }

                if (_dbCleanupTimer != null)
                {
                    _dbCleanupTimer.Stop();
                    _dbCleanupTimer.Dispose();
                    _dbCleanupTimer = null;
                }

                // -------------------------------
                // Unsubscribe events
                // -------------------------------
                _opc.OnCommandReceived -= Opc_OnCommandReceived;
                _opc.OnConnectionChange -= ConnectionChange;

                _tcp.OnMessageReceived -= Tcp_OnMessageReceived;
                _tcp.OnDisconnected -= Tcp_OnDisconnected;
                _tcp.OnReconnected -= Tcp_OnReconnected;

                // -------------------------------
                // Stop TCP queue processor
                // -------------------------------
                try
                {
                    _tcpMessageChannel.Writer.TryComplete();

                    if (_tcpProcessorCts != null)
                    {
                        _tcpProcessorCts.Cancel();
                    }

                    if (_tcpProcessorTask != null)
                    {
                        await _tcpProcessorTask;
                    }
                }
                catch (OperationCanceledException)
                {
                    _bl.InsertApplicationLog($"Station{_stationId}", "TCP processor cancelled.", DateTime.Now);
                }
                catch (Exception ex)
                {
                    _bl.InsertApplicationLog($"Station{_stationId}", "Error stopping TCP processor: " + ex.Message, DateTime.Now);
                }

                // -------------------------------
                // Disconnect TCP
                // -------------------------------
                try
                {
                    if (_tcp != null)
                    {
                        await _tcp.DisconnectAsync();
                    }
                }
                catch (Exception ex)
                {
                    _bl.InsertApplicationLog($"Station{_stationId}", "TCP disconnect error: " + ex.Message, DateTime.Now);
                }

                // -------------------------------
                // Disconnect OPC
                // -------------------------------
                try
                {
                    if (_opc != null)
                    {
                        await _opc.DisconnectOPCSessionAsync();
                    }
                }
                catch (Exception ex)
                {
                    _bl.InsertApplicationLog($"Station{_stationId}", "OPC disconnect error: " + ex.Message, DateTime.Now);
                }

                // -------------------------------
                // Dispose semaphore / CTS
                // -------------------------------
                _pingLock?.Dispose();
                _tcpProcessorCts?.Dispose();

                _bl.InsertApplicationLog($"Station{_stationId}", "Service stopped successfully.", DateTime.Now);
            }
            catch (Exception ex)
            {
                _bl.InsertApplicationLog($"Station{_stationId}", "StopAsync Error: " + ex.Message, DateTime.Now);
            }

            await base.StopAsync(cancellationToken);
        }
    }
}
