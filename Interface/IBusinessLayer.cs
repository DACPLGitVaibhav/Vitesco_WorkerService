using System;
using System.Data;

namespace Hiemdall_bridge.Interface
{
    public interface IBusinessLayer
    {
        int DeleteOldMessageLogs(int sttion);
        int InsertMessageValues(string type, string message, int sttion);
        DataTable GetConfugurationValues(int sttion);       
        DataTable GetAllCommandWithParameter(object CommandId, int sttion);
        int insertPingData(string type, string message, int sttion);
        int updateconnectionStatus(string type, int Status, int sttion);
        int InsertApplicationLog(object type, object message, DateTime datetime);
           
          }
}