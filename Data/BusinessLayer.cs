using Hiemdall_bridge;
using Hiemdall_bridge.Interface;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SQLite;

namespace WorkerService1
{
    public class BusinessLayer : IBusinessLayer
    {
        private readonly IDbLayer _dbl;
        public BusinessLayer(IDbLayer dbl) => _dbl = dbl;

        public int InsertMessageValues(string type, string message,int station)
        {
             string sql = $"INSERT INTO Message_Log{station} (Type, Message, CreatedAt) VALUES (@Type,@Message,@Timestamp)";
            var ps = new List<SQLiteParameter>
            {
                new SQLiteParameter("@Type", DbType.String) { Value = type },
                new SQLiteParameter("@Message", DbType.String) { Value = message },
                new SQLiteParameter("@Timestamp", DbType.DateTime) { Value = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") }
            };
            return _dbl.ExecSqlNonQuery(sql, CommandType.Text, ps);
        }
        public int DeleteOldMessageLogs(int station)
        {

            string sql = $@"
    BEGIN TRANSACTION;

                   DELETE FROM Message_Log{station} WHERE CreatedAt < datetime('now','-4 months');
                   
                   DELETE FROM PingData{station} WHERE CreatedAt < datetime('now','-4 months');
                   
                   
                   
                   COMMIT;";
            return _dbl.ExecSqlNonQuery(sql, CommandType.Text);

        }
        public DataTable GetConfugurationValues(int station)
        {
             string sql = $"select * from MESConfiguration where id={station}";
            return _dbl.ExecSqlDataTable(sql, CommandType.Text);
        }

        public DataTable GetAllCommandWithParameter(object CommandId, int station)
        {
             return _dbl.ExecSqlDataTable($"SELECT b.Id, a.CommandId, b.CommandName,b.RootElement,a.CommandType, a.ParamName,a.DataType,a.NodeID,a.IsActive FROM CommandParameter{station} a INNER JOIN MESCommand b ON a.CommandId = b.Id WHERE a.CommandId IN(@commandID, 12) AND a.IsActive = 1 ORDER BY a.CommandId ASC",
           // return _dbl.ExecSqlDataTable("SELECT * FROM CommandParameter where CommandId IN(@commandID, 12) AND IsActive = 1 ",

     CommandType.Text,
                new List<SQLiteParameter>
                {
                    new SQLiteParameter("@commandID", DbType.Int64) { Value = CommandId },

                    new SQLiteParameter("@IsActive", DbType.Boolean) { Value = true }
                });
        }

        public int insertPingData(string type, string message, int station)
        {
             string sql = $"INSERT INTO PingData{station} (Type, Message, CreatedAt) VALUES (@Type,@Message,@Timestamp)";
            var ps = new List<SQLiteParameter>
            {
                new SQLiteParameter("@Type", DbType.String) {Value = type },
                new SQLiteParameter("@Message", DbType.String) {Value = message },
                new SQLiteParameter("@Timestamp", DbType.DateTime) {Value = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") }
            };
            return _dbl.ExecSqlNonQuery(sql, CommandType.Text, ps);
        }

        public int updateconnectionStatus(string type, int Status, int station)
        {
           
            if (type == "PLC")
            {
                string   sql = $"UPDATE MESConfiguration SET GHPConnection = @Message WHERE ID = {station}";
                var ps = new List<SQLiteParameter>
                    {
                        new SQLiteParameter("@Message", DbType.Int32) {Value = Status },
                    };
                return _dbl.ExecSqlNonQuery(sql, CommandType.Text, ps);
            }
            else if (type == "OPC")
            {
                 string   sql = $"UPDATE MESConfiguration SET OPCConnection = @Message WHERE ID = {station} ";
                var ps = new List<SQLiteParameter>
                     {                         
                         new SQLiteParameter("@Message", DbType.Int32){Value = Status },
                     };
                return _dbl.ExecSqlNonQuery(sql, CommandType.Text, ps);
            }

            return 0;

        }
        public int InsertApplicationLog(object LogType, object Logs, DateTime LogDateTime)
        {
            return _dbl.ExecSqlNonQuery(
                "INSERT INTO ApplicationLog1 (LogType, Logs, LogDateTime) VALUES (@LogType, @Logs, @LogDateTime)",
                CommandType.Text,
                new List<SQLiteParameter>
                {
            new SQLiteParameter("@LogType",     DbType.String)   { Value = LogType     ?? DBNull.Value },
            new SQLiteParameter("@Logs",        DbType.String)   { Value = Logs        ?? DBNull.Value },
            new SQLiteParameter("@LogDateTime", DbType.DateTime) { Value = LogDateTime }
                });
        }

    }
}
