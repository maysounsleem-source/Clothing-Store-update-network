using System.Data;
using System.Net.Sockets;
using Microsoft.Data.SqlClient;
using UrbanWear.Shared;

namespace ClothingStore.Networking
{
    /// <summary>
    /// Connects the Sales screen to the network: after a sale is committed in the database,
    /// the order is sent to the manager's server and low-stock items are reported (broadcast to all cashiers).
    /// </summary>
    internal static class OrderNotifier
    {
        private const int LowStockThreshold = 3;

        public static async Task NotifyOrderAsync(int saleId, decimal total, string summary, IReadOnlyList<int> inventoryIds)
        {
            NetworkClient client = NetworkClient.Instance;
            if (!client.IsConnected) return;           // offline: the sale is already saved in the database

            try
            {
                await client.SendAsync(new NetMessage
                {
                    Type = MsgType.Order,
                    Sender = client.Name,
                    OrderId = saleId,
                    Total = total,
                    Text = summary
                });

                // the stock check is a database call: run it in the background, then report the result
                List<string> low = await Task.Run(() => FindLowStock(inventoryIds));
                foreach (string item in low)
                    await client.SendAsync(new NetMessage { Type = MsgType.LowStock, Sender = client.Name, Text = item });
            }
            catch (Exception ex) when (ex is IOException || ex is SocketException || ex is InvalidOperationException || ex is OperationCanceledException)
            {
                client.Log("Could not notify the manager: " + ex.Message);
            }
            catch (SqlException ex)
            {
                client.Log("Low-stock check failed: " + Db.Describe(ex));
            }
            catch (Exception ex)
            {
                client.Log("Unexpected notification error: " + ex.Message);
            }
        }

        /// <summary>Runs on a worker thread with its own connection.</summary>
        private static List<string> FindLowStock(IReadOnlyList<int> inventoryIds)
        {
            var result = new List<string>();
            List<int> ids = inventoryIds.Distinct().ToList();
            if (ids.Count == 0) return result;

            using (SqlConnection con = Db.OpenConnection())
            using (var cmd = new SqlCommand { Connection = con })
            {
                // only generated parameter NAMES (@id0, @id1, ...) are concatenated; every value is a parameter
                var names = new List<string>();
                for (int i = 0; i < ids.Count; i++)
                {
                    string n = "@id" + i;
                    names.Add(n);
                    cmd.Parameters.Add(n, SqlDbType.Int).Value = ids[i];
                }
                cmd.Parameters.Add("@limit", SqlDbType.Int).Value = LowStockThreshold;
                cmd.CommandText =
                    "SELECT p.Name + N' (' + s.SizeName + N' / ' + c.ColorName + N')', i.Quantity " +
                    "FROM Inventory i " +
                    "INNER JOIN Products p ON p.ProductID = i.ProductID " +
                    "INNER JOIN Sizes s ON s.SizeID = i.SizeID " +
                    "INNER JOIN Colors c ON c.ColorID = i.ColorID " +
                    "WHERE i.InventoryID IN (" + string.Join(",", names) + ") AND i.Quantity <= @limit";

                using (SqlDataReader r = cmd.ExecuteReader())
                    while (r.Read())
                        result.Add($"{r.GetString(0)}: only {r.GetInt32(1)} left in stock");
            }
            return result;
        }
    }
}
