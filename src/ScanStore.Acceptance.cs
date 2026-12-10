using System.Text;
namespace HF811Collector;

public sealed partial class ScanStore
{
    public long ScanWatermark()
    {
        lock(_gate)
        {
            using var cmd=_db.CreateCommand();cmd.CommandText="SELECT COALESCE(MAX(id),0) FROM scans";
            return Convert.ToInt64(cmd.ExecuteScalar());
        }
    }
    public (string EventId,bool Acked)? FindAcceptanceScan(long watermark,string device,string barcode)
    {
        lock(_gate)
        {
            using var cmd=_db.CreateCommand();
            cmd.CommandText="SELECT s.event_id, CASE WHEN m.event_id IS NULL THEN 0 ELSE 1 END FROM scans s LEFT JOIN mqtt_delivered m ON m.event_id=s.event_id WHERE s.id>$id AND s.device_id=$device AND s.barcode=$barcode AND s.is_duplicate=0 AND s.is_no_read=0 ORDER BY s.id LIMIT 1";
            cmd.Parameters.AddWithValue("$id",watermark);cmd.Parameters.AddWithValue("$device",device);cmd.Parameters.AddWithValue("$barcode",barcode);
            using var r=cmd.ExecuteReader();return r.Read()?(r.GetString(0),r.GetInt64(1)==1):null;
        }
    }
    public static void PairingAcceptanceSelfTest()
    {
        string dir=Path.Combine(Path.GetTempPath(),"dc-acceptance-"+Guid.NewGuid().ToString("N"));
        try
        {
            using var store=new ScanStore(Path.Combine(dir,"test.sqlite3"),0,"NOREAD");
            store.Save(Encoding.UTF8.GetBytes("A"),"scanner","test");
            string old=store.PendingMqttBatch(1).Single().EventId;store.MarkMqttDelivered(old);
            long mark=store.ScanWatermark();
            if(store.FindAcceptanceScan(mark,"scanner","A")!=null)throw new InvalidOperationException("Old ACK counted as new acceptance");
            store.Save(Encoding.UTF8.GetBytes("A"),"other","test");
            store.Save(Encoding.UTF8.GetBytes("B"),"scanner","test");
            store.Save(Encoding.UTF8.GetBytes("A"),"scanner","test");
            var match=store.FindAcceptanceScan(mark,"scanner","A")??throw new InvalidOperationException("New test scan missing");
            if(match.Acked||match.EventId==old)throw new InvalidOperationException("Unacked scan treated as accepted");
            store.MarkMqttDelivered(match.EventId);
            if(store.FindAcceptanceScan(mark,"scanner","A")?.Acked!=true)throw new InvalidOperationException("Correlated receipt missing");
        }
        finally{if(Directory.Exists(dir))Directory.Delete(dir,true);}
    }
}
