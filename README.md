# Urban Wear - Clothing Store Manager (CS312)

Windows Forms (.NET 8) application for managing a clothing store.

## Windows Forms Controls & Event Handling
- Login with validation (`ErrorProvider`) and "Remember me"
- Main window with sidebar navigation between 6 UserControls
- Products: Add / Update / Delete, search + category filter, image picker, numeric-only price box
- Sizes & Colors: add/delete with duplicate checks, `ColorDialog`
- Inventory: filters, add/remove stock with validation, status colours
- Sales: add to order, cart, remove item, total, payment method, checkout receipt
- Reports: report type + date range, CSV export (`SaveFileDialog`)

## GDI+ / Graphics / Visualization
- Reports: bar chart + trend line drawn with `Graphics` in the `Paint` event
- Dashboard: KPI card accents + sparklines and a donut chart
- Login: gradient bar and T-shirt logo drawn with `GraphicsPath`
- Inventory: stock-level bars drawn inside grid cells (`CellPainting`)
- Sizes & Colors: owner-drawn colour list and glossy colour preview
- Products: placeholder image drawn with GDI+


---

# Database Module (ADO.NET)

Windows Forms + **SQL Server** through **ADO.NET (`Microsoft.Data.SqlClient`)**.
The screens and layout are unchanged; only the data source moved from in-memory lists to the database.

## How to run
1. Open `ClothingStore.sln` in **Visual Studio 2022** (NuGet restores `Microsoft.Data.SqlClient` automatically).
2. Press **F5**. On first start the app finds a SQL Server instance (tries `(localdb)\MSSQLLocalDB`, `.\SQLEXPRESS`,
   `localhost`) and **creates the database `UrbanWearDB`, all tables and the sample data automatically**
   (it runs the embedded script `ClothingStore/Database/ClothingStore.sql`).
3. Login with the demo account created by the database script: username **`sara`**, password **`2005`** (see the `Users` seed in `Database/ClothingStore.sql`).

Manual setup (optional): run `Database/ClothingStore.sql` in SSMS / Azure Data Studio (it is idempotent).
Different server? Set the environment variable `URBANWEAR_SERVER` (server name) or `URBANWEAR_CONN` (full connection string).
All data is persistent: close and reopen the app and nothing is lost.

## Database design (`UrbanWearDB`)
```
Users(UserID PK, Username UQ, PasswordHash, FullName)
Categories(CategoryID PK, Name UQ)
Products(ProductID PK, Name UQ, CategoryID FK->Categories, Price CHECK>0, ImageData VARBINARY NULL, CreatedAt)
Sizes(SizeID PK, SizeName UQ)
Colors(ColorID PK, ColorName UQ, HexCode)
Inventory(InventoryID PK, ProductID FK->Products (cascade), SizeID FK->Sizes, ColorID FK->Colors,
          Quantity CHECK>=0, UQ(ProductID,SizeID,ColorID))
Sales(SaleID PK, SaleDate, CustomerName NULL, PaymentMethod, TotalAmount CHECK>=0, UserID FK->Users)
SaleItems(SaleItemID PK, SaleID FK->Sales (cascade), InventoryID FK->Inventory, Quantity CHECK>0, UnitPrice)
```
Sample data: 1 user, 4 categories, 7 sizes, 5 colors, 8 products, 16 inventory variants and 15 sales from the last 7 days.

## Where each requirement is implemented
| Requirement | Where |
|---|---|
| Connection string, `SqlConnection`, open/close with `using`, connection errors | `Db.cs` (`EnsureDatabase`, `OpenConnection`, `Describe`), `Program.cs` |
| `ExecuteReader` (many rows) | `ucSizesColors.LoadSizes/LoadColors`, `ucSales.LoadTiles`, `ucDashboard.LoadDashboard` |
| `ExecuteScalar` (count/sum/single value) | `frmLogin`, `ucDashboard` KPI cards, duplicate checks in `ucProducts`, `ucInventory`, `ucSizesColors`, product picture |
| CRUD with `ExecuteNonQuery` + affected rows | **Products** (`ucProducts`: Add/Update/Delete), **Inventory** (`ucInventory`: Add / Remove stock = UPDATE), **Sizes & Colors** (add/delete), **Sales** (insert) |
| Parameterized SQL everywhere | all `cmd.Parameters.Add(..., SqlDbType.X)` calls - no string concatenation with user input |
| Search + filtering (in SQL) | Products: name search + category filter; Inventory: name search + size + color filters; Sales: product search; Reports: date range |
| `DataTable` / `SqlDataAdapter.Fill` (disconnected) vs `SqlDataReader` (connected) | `Db.GetTable`, `ucProducts.ReloadProducts`, `ucInventory.ReloadInventory`, `ucReports.GenerateReport` |
| Data binding (`BindingSource`, `DataBindings`) | Products: grid + name/category/price controls bound to the selected record; Inventory, Sales cart, Reports, Dashboard grids bound to DataTables |
| `DataGridView` | every screen |
| Refresh after Insert/Update/Delete | each operation re-queries the database and rebinds (`ReloadProducts(id)`, `ReloadInventory(id)`, `LoadSizes`, ...) |
| Record selection and editing | Products: select row -> values load into controls -> edit -> Update (by Primary Key) |
| Input validation | empty/too long names, invalid price, missing category/payment, duplicates, stock limits, date range |
| Exception handling (`try/catch/SqlException/finally`) | every DB call; `Db.Describe` maps error numbers (duplicate 2627/2601, constraint 547, NULL 515, connection, missing table...) to clear messages |
| **Transaction** (`BeginTransaction`, `Commit`, `Rollback`) | `ucSales.BtnCheckout_Click`: insert sale + for every line (reduce stock + insert sale item) as one unit |
| Reports / statistics / charts | `ucReports` (sales per day, inventory by category, top products + totals/averages + GDI+ bar chart + CSV export); `ucDashboard` (KPIs, sparklines, donut chart, recent sales, low stock) |

## How to test the transaction (Commit and Rollback)
* **Commit:** Sales -> *Add to order* (choose size/color) -> *Checkout*. A row appears in `Sales` and `SaleItems`
  and the stock goes down in Inventory.
* **Rollback:** add an item to the order, then in SSMS set that variant's stock to 0
  (`UPDATE Inventory SET Quantity = 0 WHERE InventoryID = <id>`), and press *Checkout*.
  The stock update fails inside the transaction, everything is rolled back and **no** row is added to `Sales`/`SaleItems`.

---

# Multithreading, Asynchronous Programming & Network Module (Lab 11 / 12 / 13)

The solution now has **two projects**:

| Project | Role |
|---|---|
| `ClothingStore` | The store application = the **cashier / TCP client** (Reports use background tasks, Sales sends orders over TCP) |
| `ClothingStore.Server` | The **manager's TCP server** window (clients, received orders, log, broadcast) |
| `Shared/Protocol.cs` | Message types + framing, linked into both projects so they always speak the same protocol |

## How to run the network part
1. Open `ClothingStore.sln` in Visual Studio 2022 (.NET 8). Build the solution.
2. Start the **server** first: right-click `ClothingStore.Server` -> *Debug* -> *Start New Instance*. Keep the port `5000` and press **Start server**.
3. Start the store app: right-click `ClothingStore` -> *Debug* -> *Start New Instance*. Log in with the demo account (`sara` / `2005`), click **Network** in the sidebar, keep `127.0.0.1` and `5000`, press **Connect**.
4. Start a **second** `ClothingStore` instance the same way and connect it too (use another cashier name, e.g. `sara2`).
5. Different computers: use the server computer's IP address instead of `127.0.0.1` and allow the port in the Windows Firewall.

Default configuration: **IP `127.0.0.1`, port `5000`** (both are text boxes, nothing is hard-coded).

## What travels over the network (project-specific feature)
* **Checkout (Sales)** -> after the database transaction commits, the cashier sends an `ORDER` message (order id, total, items). The server shows it in the *Orders* grid, adds it to its counters, **replies with an ACK** and **notifies the other cashiers**.
* **Low stock** -> after a sale the client checks the remaining stock (in the background); items with 3 or fewer pieces are sent as `LOWSTOCK` and the server **broadcasts** them to every cashier.
* **Messages** -> cashiers can chat with the manager; the manager can **broadcast** a message to all cashiers.

## Multithreading & asynchronous features (Reports screen)
* **Analyze range**: one SQL query per day of the selected range, spread over 4 parallel workers started with `Task.Run`, awaited with `Task.WhenAll`. Each worker has its own connection.
* **Progress**: `Progress<T>` -> `ProgressBar` + status label (Ready / Processing / Completed / Cancelled / Failed). The percentage is the real number of days finished.
* **Cancel**: `CancellationTokenSource` + `ThrowIfCancellationRequested` + `OperationCanceledException`; controls are restored and the operation can be started again. Leaving the Reports screen also cancels it.
* **Synchronization**: the shared results list and the "days done" counter are protected with `lock`.
* **CSV export** is asynchronous (`StreamWriter.WriteLineAsync`) with progress and cancel (a cancelled export deletes the partial file).
* **Exceptions**: `try/catch/finally` everywhere; `SqlException`, `IOException`, `UnauthorizedAccessException` and cancellation are handled separately.

## Network features (TCP)
* **Server**: `TcpListener`, `Start()`, `AcceptTcpClientAsync`, `Stop()`; one independent `Task` per client; connected clients in a `List` protected by `lock`; a `SemaphoreSlim` per client so concurrent writes cannot corrupt the stream.
* **Client**: `TcpClient`, `ConnectAsync` (5 s timeout), `GetStream()`, an asynchronous receive loop that runs while connected, `Disconnect`, and reconnect.
* **Framing**: every message = 4-byte big-endian length + UTF-8 JSON (`Encoding.UTF8.GetBytes/GetString`), read with `ReadAsync` until all bytes arrive. Remote disconnection is detected when `ReadAsync` returns 0.
* **Thread-safe UI**: network events come from background tasks and are shown with `InvokeRequired` + `BeginInvoke`.
* **Validation**: empty address, invalid port, empty name / message, sending while disconnected, starting a running server, connecting an already connected client; buttons are enabled / disabled by state.
* **Errors handled**: server not running, wrong address / port, port in use, connection timeout, lost connection, server shutdown while clients are connected (`SocketException`, `IOException`, `OperationCanceledException`).
* **Graceful shutdown**: closing the server window stops the listener and closes all clients first; closing / logging out of the store app disconnects the client first.

## Quick test list
1. Start the server -> status *Listening on port 5000*. Start it again -> warning. Start a second server on the same port -> *port in use* message.
2. Connect two cashiers -> both appear in *Connected clients*. A cashier connecting with an empty address / port `99999` / wrong port -> clear message, no crash.
3. Make a sale in cashier 1 -> order appears on the server, cashier 1 gets the confirmation, cashier 2 gets a notification. Sell down an item to 3 or fewer -> *LOW STOCK* shown on both cashiers.
4. Type a message in a cashier and in the server's broadcast box -> everybody receives it.
5. Close cashier 1 -> server logs the disconnection, cashier 2 keeps working.
6. Press *Stop server* -> cashiers show *The server is shutting down*; start the server again and reconnect.
7. Reports -> choose a range of 1-5 years -> *Analyze range*: the window stays responsive, the progress moves, *Cancel* works, run it again.

