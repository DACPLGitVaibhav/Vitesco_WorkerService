using Hiemdall_bridge.Interface;
using Microsoft.Extensions.Options;
using Opc.Ua;
using Opc.Ua.Client;
using MonitoredItem = Opc.Ua.Client.MonitoredItem;

namespace WorkerService1
{

    class OPCUA : IOpcClient
    {
        private readonly IBusinessLayer _bl;
        public event Action<string>? OnCommandReceived;
        public event Action<bool>? OnConnectionChange;
        private string? _lastCommand = null;
        public List<ParameterSpec> paraSpecs = new List<ParameterSpec>();
        private Session? session;        
        private string? endpointUrl;
        private string? eventNode;
        private Subscription? _subscription;       
        private ApplicationConfiguration? _appConfig;
        private bool InstantConnection;
        private bool _isConnecting = false;       
        private Timer timer;
        private readonly AppSettings _settings;
        private  int _stationId;
        public OPCUA(IBusinessLayer bl, IOptions<AppSettings> settings)
        {
            _bl = bl;
            _settings = settings.Value;
          
        }
        public async Task ConnectAsync(string endpointUrl, string eventNode)
        {
            this.endpointUrl = endpointUrl;
            this.eventNode = eventNode;
            _ = Task.Run(async () =>
            {
                await ConnectInternalAsync();
            });
            timer = new Timer(TimerCallback, null, TimeSpan.Zero, TimeSpan.FromSeconds(20));

        }        

        public void SetStationId(int stationId)
        {
            _stationId = stationId;
        }

        [Obsolete]
        private void TimerCallback(object state)
        {
            if (_isConnecting)
            {
                _bl.InsertApplicationLog($"Station{_stationId}","OPC UA TimerCallback: " + "Timer already in progress skipping",DateTime.Now);
                return;
            }

            Task.Run(async () =>
            {
                try
                {
                    // ✅ Safe null + connection check
                    if (session == null || !session.Connected)
                    {
                        await HandleReconnect("Session null or disconnected");
                        return;
                    }

                    // ✅ Health check read
                    session.ReadValue("ns=3;s=\"DB_MES_ST01\".\"MES_PLC\".\"Var_Int\"[24]");
                }
                catch (NullReferenceException ex)
                {
                    await HandleReconnect("Session null");
                    _bl.InsertApplicationLog($"Station{_stationId}","NullReference: " + ex.Message,DateTime.Now);
                }
                catch (Opc.Ua.ServiceResultException ex)
                {
                    // ✅ Proper OPC error handling
                    if (ex.StatusCode == StatusCodes.BadSecureChannelClosed ||
                        ex.StatusCode == StatusCodes.BadNotConnected)
                    {
                        await HandleReconnect($"OPC Error: {ex.StatusCode}");
                    }
                    else
                    {
                        _bl.InsertApplicationLog($"Station{_stationId}", "OPC Error: " + ex.Message, DateTime.Now);
                    }
                }
                catch (Exception ex)
                {
                    _bl.InsertApplicationLog($"Station{_stationId}", "TimerCallback General Error: " + ex.Message, DateTime.Now);
                }
            });
        }

        [Obsolete]
        private async Task HandleReconnect(string reason)
        {
            if (_isConnecting)
                return;


            await ConnectInternalAsync();

            if (session == null || !session.Connected)
            {
                OnConnectionChange?.Invoke(false);
            }
           
        }

        [Obsolete]
        private async Task ConnectInternalAsync()
        {

            // Prevent multiple simultaneous connection attempts
            if (_isConnecting)
            {               
                return;
            }

            try
            {
                _isConnecting = true;
                if(InstantConnection)
                {
                    OnConnectionChange?.Invoke(false);
                }

                // Clean up old connection
                await DisconnectOPCSessionAsync();

                if (_appConfig == null)
                {
                    var basePath = @"C:\OPC\Certificates";

                    _appConfig = new ApplicationConfiguration
                    {
                        ApplicationName = $"Hiemdall_Station{_stationId}",
                        ApplicationType = ApplicationType.Client,

                        SecurityConfiguration = new SecurityConfiguration
                        {
                            ApplicationCertificate = new CertificateIdentifier
                            {
                                StoreType = "Directory",
                                StorePath = Path.Combine(basePath, "Own"),
                                SubjectName = "CN=MyClient"
                            },

                            TrustedPeerCertificates = new CertificateTrustList
                            {
                                StoreType = "Directory",
                                StorePath = Path.Combine(basePath, "TrustedPeers")
                            },

                            TrustedIssuerCertificates = new CertificateTrustList
                            {
                                StoreType = "Directory",
                                StorePath = Path.Combine(basePath, "TrustedIssuers")
                            },

                            RejectedCertificateStore = new CertificateTrustList
                            {
                                StoreType = "Directory",
                                StorePath = Path.Combine(basePath, "Rejected")
                            },

                            AutoAcceptUntrustedCertificates = true
                        },

                        TransportQuotas = new TransportQuotas
                        {
                            OperationTimeout = 60000
                        },

                        ClientConfiguration = new ClientConfiguration
                        {
                            DefaultSessionTimeout = 60000
                        }
                    };

                    // 🔥 VERY IMPORTANT
                    await _appConfig.Validate(ApplicationType.Client);
                }                // Create session without certificate
                session = await Session.Create( _appConfig, new ConfiguredEndpoint(null, new EndpointDescription(endpointUrl)),
                  true, $"Hiemdall{_stationId}", 60000,  new UserIdentity(new AnonymousIdentityToken()), null);

                if (session != null && session.Connected)
                {
                    CreateSubscription();                 
                    OnConnectionChange?.Invoke(true);
                    InstantConnection=false;
                    
                    
                }
            }
            catch (Exception ex)
            {
                _bl.InsertApplicationLog($"Station{_stationId}", $"Connection failed: {ex.Message}",DateTime.Now);

            }
            finally
            {
                _isConnecting = false;
            }
        }

        private void CreateSubscription()
        {
            try
            {
                if (session == null || !session.Connected || string.IsNullOrEmpty(eventNode))
                    return;
                if (_subscription != null)
                    return;

                if (session.DefaultSubscription == null)
                    return;

                _subscription = new Subscription(session.DefaultSubscription)
                {
                    PublishingInterval = 300,
                    PublishingEnabled = true,
                    DisplayName = $"HiemdallSubscription{_stationId}"
                };

                session.AddSubscription(_subscription);
                _subscription.Create();

                var item = new MonitoredItem(_subscription.DefaultItem)
                {
                    DisplayName = $"PLC_Command{_stationId}",
                    StartNodeId = NodeId.Parse(eventNode),
                    AttributeId = Attributes.Value,
                    MonitoringMode = MonitoringMode.Reporting,
                    SamplingInterval = 200,   // 🔥 faster                              
                };
                // Add filter to only notify on actual value changes
                item.Filter = new DataChangeFilter
                {
                    Trigger = DataChangeTrigger.StatusValue,
                    DeadbandType = 0,
                    DeadbandValue = 0
                };
                item.Notification += CommandItem_Notification;
                _subscription.AddItem(item);
                _subscription.ApplyChanges();

                _bl.InsertApplicationLog($"Station{_stationId}", $"Created Subscription ", DateTime.Now);
            }
            catch (Exception ex)
            {
                _bl.InsertApplicationLog($"Station{_stationId}", $"CreateSubscription Error: {ex.Message}", DateTime.Now);
            }
        }

        private void CleanupSubscription()
        {
            try
            {
                if (_subscription != null)
                {
                    foreach (var item in _subscription.MonitoredItems)
                        item.Notification -= CommandItem_Notification;
                    _subscription.RemoveItems(_subscription.MonitoredItems);
                    _subscription.Delete(true);
                    _subscription.Dispose();
                    _subscription = null;
                    _bl.InsertApplicationLog($"Station{_stationId}", $"Subscription Cleaned", DateTime.Now);
                }
            }
            catch (Exception ex)
            {
                _subscription = null;
                _bl.InsertApplicationLog($"Station{_stationId}", "CleanupSubscription Error : " + ex.Message, DateTime.Now);
            }
        }

        private void CommandItem_Notification(MonitoredItem item, MonitoredItemNotificationEventArgs e)
        {
            try
            {
                foreach (var dataValue in item.DequeueValues())
                {
                    if (dataValue?.Value == null) continue;

                    var raw = dataValue.Value.ToString();
                    if (_lastCommand == raw) continue;

                    _lastCommand = raw;
                    OnCommandReceived?.Invoke(raw!);
                   
                }
               
            }
            catch (Exception ex)
            {
                _bl.InsertApplicationLog($"Station{_stationId}", $"CommandItem_Notification Error: {ex.Message}", DateTime.Now);
            }
        }

        public async Task<Dictionary<string, object>> ReadValuesCollection(List<string> nodeIds)
        {
            if (_isConnecting || session == null || InstantConnection)
                return null;

            try
            {
                if (nodeIds == null || nodeIds.Count == 0)
                    return null;

                ReadValueIdCollection nodesToRead = new ReadValueIdCollection();
                foreach (string nodeId in nodeIds)
                {
                    nodesToRead.Add(new ReadValueId
                    {
                        NodeId = new NodeId(nodeId),
                        AttributeId = Attributes.Value
                    });
                }

                using var cts = new CancellationTokenSource(5000);
                var response = await session.ReadAsync(
                    null,
                    0,
                    TimestampsToReturn.Both,
                    nodesToRead,
                    cts.Token);

                if (response?.Results == null)
                    return null;

                var result = new Dictionary<string, object>();
                for (int i = 0; i < response.Results.Count && i < nodeIds.Count; i++)
                {
                    result[nodeIds[i]] = response.Results[i].Value;
                }
                return result;
            }
            //catch (Opc.Ua.ServiceResultException ex)
            //{
            //    // ✅ Proper OPC error handling
            //    if (ex.StatusCode == StatusCodes.BadSecureChannelClosed ||
            //        ex.StatusCode == StatusCodes.BadNotConnected)
            //    {
            //        await HandleReconnect($"OPC Error: {ex.StatusCode}");
            //    }
            //    return null;
            //}
            catch (Exception ex)
            {
                _bl.InsertApplicationLog($"Station{_stationId}", $"ReadValuesCollection Error: {ex.Message}", DateTime.Now);
                return null;
            }
        }

        public async Task<bool> WriteValuesCollection(Dictionary<string, object> values)
        {
            if (_isConnecting || session == null || InstantConnection)
                return false;

            try
            {
                if (values == null || values.Count == 0)
                    return false;

                using var cts = new CancellationTokenSource(5000);
                WriteValueCollection writeCollection = new WriteValueCollection();

                foreach (var item in values)
                {
                    WriteValue writeValue = new WriteValue
                    {
                        NodeId = NodeId.Parse(item.Key),
                        AttributeId = Attributes.Value,
                        Value = new DataValue { Value = item.Value }
                    };
                    writeCollection.Add(writeValue);
                }

                WriteResponse writeResponse = await session.WriteAsync(
                    null,
                    writeCollection,
                    cts.Token);

                if (writeResponse?.Results == null)
                    return false;

                bool allGood = true;
                for (int i = 0; i < writeResponse.Results.Count; i++)
                {
                    if (StatusCode.IsBad(writeResponse.Results[i]))
                    {
                        allGood = false;
                        string failedNode = values.Keys.ElementAt(i);
                        _bl.InsertApplicationLog($"Station{_stationId}", $"Write failed for Node: {failedNode}, Status: {writeResponse.Results[i]}", DateTime.Now);
                    }
                }
                return allGood;
            }
            catch (Opc.Ua.ServiceResultException ex)
            {
                // ✅ Proper OPC error handling
                if (ex.StatusCode == StatusCodes.BadSecureChannelClosed ||
                    ex.StatusCode == StatusCodes.BadNotConnected ||
                    ex.StatusCode == StatusCodes.BadRequestInterrupted || !InstantConnection)
                {
                    InstantConnection = true;
                    await HandleReconnect($"OPC Error: {ex.StatusCode}");
                }
                return false;
            }
            catch (Exception ex)
            {
                _bl.InsertApplicationLog($"Station{_stationId}", $"WriteValuesCollection Error: {ex.Message}", DateTime.Now);
                return false;
            }
        }

        public async Task DisconnectOPCSessionAsync()
        {
            try
            {
                CleanupSubscription();

                if (session != null)
                {
                    await Task.Run(() => session.Close());
                    session.Dispose();
                    session = null;
                }
                _bl.InsertApplicationLog($"Station{_stationId}", $"Successfully Disconnected", DateTime.Now);
            }
            catch (Exception ex)
            {
                session = null;
                _bl.InsertApplicationLog($"Station{_stationId}", $"Disconnect Error: {ex.Message}", DateTime.Now);
            }
            finally
            {
                session = null;
            }
        }

    }


    public enum PlcDataType
    {
        Bool,
        Word,
        DWord,
        Int,
        DInt,
        Real,
        Lreal,
        String,
        Char,
        Date_and_time
    }

    public class ParameterSpec
    {
        public string CommandName { get; set; } = string.Empty;
        public string ParameterName { get; set; } = string.Empty;
        public string Address { get; set; } = string.Empty;
        public string value { get; set; } = string.Empty;
        public PlcDataType Data_Type { get; set; }
    }
}
