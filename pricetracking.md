# Item Price Tracking — Architecture & Development Roadmap

> **Status:** Planning only (no code implemented yet).  
> **Goal:** Let Vyaya users record unit prices of individual items per store (during **SMS Review**, **Manual Entry**, or directly from **Analytics**) so they can compare prices across shops and decide where to buy each item next month — 100% offline in SQLite.

---

## 1. Problem & Example

The same product often costs different amounts at different stores:

| Item | Quantity | Store | Price | Normalized Rate | Best Deal |
| :--- | :--- | :--- | :--- | :--- | :--- |
| Red Label Tea Powder | 250 g | Reliance Smart Point | ₹151 | ₹604 / kg | — |
| Red Label Tea Powder | 250 g | BigBasket | ₹147 | ₹588 / kg | **✅ Cheapest (Save ₹4)** |

When checking next month's grocery purchase inside **Analytics**, the user immediately sees:
- Which store has the lowest price for each item.
- How much they save compared to other recorded stores.
- A fair **per-unit rate** (`₹/kg`, `₹/L`, `₹/pc`) when pack sizes differ (e.g., `250 g` vs `500 g`).

---

## 2. Database Design (3 Additive SQLite Tables)

All tables are **100% additive** via `CreateTableAsync<T>()` in `AppDatabase.InitializeAsync()` — existing user expenses and SMS drafts are completely untouched. All writes will use `AppDatabase.WriteLock` (`SemaphoreSlim`) for concurrency safety.

### Table 1: `Stores` (Master Store List)
| Column | Type | Constraints | Notes |
| :--- | :--- | :--- | :--- |
| `Id` | `int` | `PRIMARY KEY AUTOINCREMENT` | Compact FK matching `Categories` |
| `Name` | `string` | `NOT NULL, MaxLength(120)` | Display name (e.g., `Reliance Smart Point`) |
| `NormalizedName` | `string` | `UNIQUE INDEX, NOT NULL, MaxLength(120)` | Trimmed lowercase key (prevents `BigBasket` vs `bigbasket `) |
| `CreatedAtUtc` | `DateTime` | `NOT NULL` | |
| `UpdatedAtUtc` | `DateTime` | `NOT NULL` | |

### Table 2: `Items` (Master Item List)
| Column | Type | Constraints | Notes |
| :--- | :--- | :--- | :--- |
| `Id` | `int` | `PRIMARY KEY AUTOINCREMENT` | |
| `Name` | `string` | `NOT NULL, MaxLength(160)` | Display name (e.g., `Red Label Tea Powder`) |
| `NormalizedName` | `string` | `UNIQUE INDEX, NOT NULL, MaxLength(160)` | Trimmed lowercase key |
| `DefaultUnit` | `string` | `NOT NULL, MaxLength(16)` | Last-used unit (`g`, `kg`, `ml`, `L`, `pcs`, `pack`, `dozen`) |
| `Category` | `string?` | `MaxLength(100)` | Optional link to category name (e.g., `Groceries`) |
| `CreatedAtUtc` | `DateTime` | `NOT NULL` | |
| `UpdatedAtUtc` | `DateTime` | `NOT NULL` | |

### Table 3: `ItemPrices` (Latest Price per Item + Store — Upsert)
| Column | Type | Constraints | Notes |
| :--- | :--- | :--- | :--- |
| `Id` | `int` | `PRIMARY KEY AUTOINCREMENT` | |
| `ItemId` | `int` | `INDEX, NOT NULL` | FK → `Items.Id` |
| `StoreId` | `int` | `INDEX, NOT NULL` | FK → `Stores.Id` |
| `Quantity` | `decimal` | `NOT NULL` | e.g., `250`, `1`, `0.5` (`decimal`, never `double`) |
| `Unit` | `string` | `NOT NULL, MaxLength(16)` | `g`, `kg`, `ml`, `L`, `pcs`, `pack`, `dozen` |
| `Price` | `decimal` | `NOT NULL` | Exact shelf/bill price in INR (`decimal`) |
| `LastSourceExpenseId` | `Guid?` | nullable | Optional reference to the expense that last updated this row |
| `UpdatedAtUtc` | `DateTime` | `INDEX, NOT NULL` | Timestamp of the last price update |

**Unique Composite Index (Growth Control):**
```sql
CREATE UNIQUE INDEX IF NOT EXISTS idx_item_prices_item_store
ON ItemPrices(ItemId, StoreId);
```

> **Why this keeps the database small:**  
> Instead of appending a new row on every purchase, `ItemPrices` performs an **upsert** on `(ItemId, StoreId)`. If the item + store combination already exists, its `Quantity`, `Unit`, `Price`, `LastSourceExpenseId`, and `UpdatedAtUtc` are **updated in place**.  
> Even after years of use, 200 unique items × 5 stores = **at most 1,000 rows**.

### Unit Normalization (Fair Comparison)
Computed in `PriceTrackingService` using `decimal` arithmetic (not hard-coded in UI):
- **Weight (`g`, `kg`)** → normalized to **₹ / kg**
  - `g`: `price / (quantity / 1000m)`
  - `kg`: `price / quantity`
- **Volume (`ml`, `L`)** → normalized to **₹ / L**
  - `ml`: `price / (quantity / 1000m)`
  - `L`: `price / quantity`
- **Count (`pcs`, `dozen`)** → normalized to **₹ / pc**
  - `dozen`: `price / (quantity * 12m)`
  - `pcs`: `price / quantity`
- **Pack / Other (`pack`, `other`)** → compared only when units match; otherwise displays raw price with a subtle *"different unit"* note so Vyaya never shows misleading math.

### Optional Normalization Rule for Store Names
Before inserting/looking up a store or item:
- Trim leading/trailing whitespace and collapse repeated spaces (`"  Big   Basket "` → `"Big Basket"`).
- Compute `NormalizedName = cleaned.ToLowerInvariant()`.
- Optional later enhancement: store alias mapping (e.g., `"BB"` → `"BigBasket"` or `"RELIANCE SMART"` → `"Reliance Smart Point"`).

---

## 3. Architecture & File Plan (MVVM + DI)

Follows Vyaya's existing separation of concerns (`Views → ViewModels → Services → Repositories → AppDatabase`).

### New Files
| Layer | File | Responsibility |
| :--- | :--- | :--- |
| Model | `src/Vyaya/Models/Store.cs` | `Stores` SQLite table entity |
| Model | `src/Vyaya/Models/Item.cs` | `Items` SQLite table entity |
| Model | `src/Vyaya/Models/ItemPrice.cs` | `ItemPrices` SQLite table entity + `ItemPriceUnit` enum/constants |
| Model | `src/Vyaya/Models/ItemPriceComparison.cs` | Read models (`ItemPriceEntryDraft`, `StorePriceQuote`, `ItemComparisonSummary`) |
| Data | `src/Vyaya/Data/IPriceTrackingRepository.cs` & `PriceTrackingRepository.cs` | CRUD + atomic upsert on `(ItemId, StoreId)` + `Stores`/`Items` master lookup with `AppDatabase.WriteLock` |
| Service | `src/Vyaya/Services/IPriceTrackingService.cs` & `PriceTrackingService.cs` | Name normalization, unit normalization (`₹/kg`, `₹/L`, `₹/pc`), upsert batch save, comparison ranking, autocomplete suggestions |
| Tests | `tests/Vyaya.Tests/Services/PriceTrackingServiceTests.cs` | Unit & SQLite integration tests |

### Modified Files
| Layer | File | Planned Change |
| :--- | :--- | :--- |
| Data | `src/Vyaya/Data/AppDatabase.cs` | Create `Stores`, `Items`, `ItemPrices` tables and indexes (incl. unique `(ItemId, StoreId)` index) |
| DI | `src/Vyaya/MauiProgram.cs` | Register `IPriceTrackingRepository` and `IPriceTrackingService` as singletons |
| ViewModel | `src/Vyaya/ViewModels/SmsReviewViewModel.cs` | Add optional `ItemPrices` list in the **Review & Edit** modal; pre-populate store name from `EditMerchantName`; save/upsert items on approval |
| View | `src/Vyaya/Views/SmsReviewPage.xaml` | Add collapsible **"Track Item Prices (Optional)"** section inside the Review & Edit modal sheet |
| ViewModel | `src/Vyaya/ViewModels/AddExpenseViewModel.cs` | Same optional `ItemPrices` list; pre-populate store name from `TitleOrMerchant`; save/upsert items on save; optional *"Use Items Total"* helper |
| View | `src/Vyaya/Views/AddExpensePage.xaml` | Add collapsible **"Track Item Prices (Optional)"** section matching SMS Review UX |
| ViewModel | `src/Vyaya/ViewModels/MonthlySummaryViewModel.cs` | Add view mode toggle (`Spending` \| `Price Tracker`), search/filter, comparison list, quick Add/Edit/Delete price modal |
| View | `src/Vyaya/Views/MonthlySummaryPage.xaml` | Add segmented tab pill (`Spending` \| `Price Tracker`) + Price Comparison dashboard UI |
| Tests | `tests/Vyaya.Tests/ViewModels/AppUpdateViewModelTests.cs` | Pass mock `IPriceTrackingService` where `MonthlySummaryViewModel` is constructed |

> **Reuse Note:** Keep item-row entry logic and validation in a shared helper (e.g., `ItemPriceEntryDraft` + `PriceTrackingService`) or a small reusable `ContentView` control (`src/Vyaya/Controls/ItemPriceEntrySection.xaml`) so `SmsReviewPage` and `AddExpensePage` never duplicate XAML or logic.

---

## 4. User Flows & Screen Wireframes

### Flow A — SMS Review Page (`Review & Edit` Modal)
1. User taps **Review & Edit ✏️** on a bank debit SMS (e.g., `₹1,250 — Reliance Smart Point`).
2. Existing fields (`Amount`, `Merchant`, `Date`, `Time`, `Category`, `Payment Method`, `Note`) stay unchanged.
3. Below `Note`, a compact collapsible card appears:
   ```text
   ┌─────────────────────────────────────────────┐
   │ 🏷️ Track Item Prices (Optional)         [▾] │
   │ Store: [ Reliance Smart Point         ]     │  ← pre-populated from SMS Merchant
   │                                             │
   │ + Item: [ Red Label Tea Powder        ]     │  ← autocomplete from Items table
   │   Qty:  [ 250 ]  Unit: [ g ▾ ]  ₹ [ 151 ]   │
   │   [ + Add Another Item ]                    │
   │                                             │
   │ • Red Label Tea Powder (250 g) — ₹151   [✕] │
   └─────────────────────────────────────────────┘
   ```
4. User taps **Add to Ledger ✅**:
   - Expense is saved to `Expenses` as usual (linked `ApprovedExpenseId`).
   - Each entered item upserts its Store (`Stores`), Item (`Items`), and `(ItemId, StoreId)` price (`ItemPrices`).
   - If no items were added, **nothing** is written to the price tables (zero friction).
   - If the user edits `Merchant Name` before adding items, the Store field updates automatically (unless the user manually edited the Store field).

### Flow B — Manual Entry Page (`Add Expense`)
1. User fills `Amount`, `Merchant / Store`, `Payment Method`, `Category`, `Date`, `Note`.
2. Expands **🏷️ Track Item Prices (Optional)**:
   - Store name auto-fills from `Merchant / Store`.
   - Same item + quantity + unit + price entry rows and autocomplete suggestions.
   - Optional quick button: **`Use Items Total (₹151)`** to copy the summed item prices into the main expense `Amount` field.
3. Tapping **Save Expense** saves the expense and upserts all item prices in one flow.

### Flow C — Analytics Page (`Price Tracker` Dashboard)
A segmented pill sits at the top of `MonthlySummaryPage`:

```text
[   Spending   |   Price Tracker   ]
```

Inside **Price Tracker**:
- **Search bar:** search by item name or store name (e.g., `"tea"`).
- **Summary strip:** Total Tracked Items • Total Stores • Potential Savings across best deals.
- **Action button:** **`+ Add / Update Price`** (lets user quickly record a shelf price while browsing a shop even without logging an expense).
- **Item Comparison Cards** (sorted alphabetically or by biggest savings):
  ```text
  ┌──────────────────────────────────────────────────────┐
  │ Red Label Tea Powder                    Save ₹4 🟢   │
  │ 🏆 Best: BigBasket — ₹147 (250 g) • ₹588/kg          │
  ├──────────────────────────────────────────────────────┤
  │  1. BigBasket              250 g    ₹147  (₹588/kg)  │
  │     Updated 22 Dec 2026                     [BEST]   │
  │  2. Reliance Smart Point   250 g    ₹151  (₹604/kg)  │
  │     Updated 18 Dec 2026                      +₹4     │
  └──────────────────────────────────────────────────────┘
  ```
- **Item/Store Management:** Tapping a row lets the user edit the price/quantity or delete an outdated entry.

---

## 5. Edge Cases & Safeguards

1. **Duplicate names with different casing/spacing**  
   `"big basket"`, `"Big Basket "`, and `"BIG BASKET"` collapse to the same `NormalizedName` (`"big basket"`). Autocomplete chips encourage picking existing stores/items instead of re-typing.
2. **Existing `(ItemId, StoreId)` update rule**  
   When saving `Red Label Tea Powder` + `BigBasket`:
   - If the row already exists → overwrite `Quantity`, `Unit`, `Price`, `LastSourceExpenseId`, `UpdatedAtUtc`.
   - Never create a second row for the same `(ItemId, StoreId)` pair.
3. **Different pack sizes across stores**  
   Example: `250 g @ ₹147` (`₹588/kg`) vs `500 g @ ₹285` (`₹570/kg`).  
   Comparison ranks by **normalized unit price** when units are compatible (`g`/`kg`, `ml`/`L`, `pcs`/`dozen`), so the user sees the genuinely cheaper rate.
4. **Incompatible units**  
   Example: `250 g @ ₹147` vs `1 pack @ ₹150`.  
   Comparison displays both entries clearly with a *"Cannot normalize unit"* hint rather than guessing.
5. **Empty / invalid item rows**  
   - Blank item name, `Quantity <= 0`, or `Price <= 0` blocks adding the row with a clear inline message.
   - Expense save never fails silently — item price upsert runs cleanly after the expense row is created.
6. **Partial / multi-item bills**  
   Sum of tracked items does **not** have to equal the total bill amount (a user might record ₹1,500 at Reliance Smart Point and only track the 2 items they care about comparing).
7. **Decimal precision**  
   All prices, quantities, and unit rates use `decimal` (matching `AGENTS.md`).
8. **Offline & privacy**  
   100% local SQLite — zero external APIs, zero uploads, zero new permissions.
9. **Local Wi-Fi Web Access compatibility**  
   Not required in v1, but keeping all logic inside `IPriceTrackingService` makes adding `/api/prices/*` REST endpoints later straightforward.

---

## 6. Phased Development Roadmap

### Phase 1 — Database, Repositories & Service Layer
- [ ] Add `Store`, `Item`, `ItemPrice`, and comparison DTO models.
- [ ] Register `Stores`, `Items`, `ItemPrices` tables + unique `(ItemId, StoreId)` index in `AppDatabase.cs`.
- [ ] Implement `IPriceTrackingRepository` / `PriceTrackingRepository` with `WriteLock` and atomic upsert.
- [ ] Implement `IPriceTrackingService` / `PriceTrackingService` with normalization, unit conversion, autocomplete search, and cheapest-store ranking.
- [ ] Register services in `MauiProgram.cs`.
- [ ] Add unit tests in `PriceTrackingServiceTests.cs` (normalization, upsert updates in place, no duplicate rows, unit conversion, ranking, edge cases).

### Phase 2 — Item Entry in SMS Review & Manual Entry
- [ ] Build reusable `ItemPriceEntrySection` control (or shared helper model) with Store field, Item autocomplete, Quantity, Unit picker, Price, and chips list.
- [ ] Integrate collapsible section into `SmsReviewPage` / `SmsReviewViewModel` with store auto-populated from SMS `MerchantName`.
- [ ] Integrate collapsible section into `AddExpensePage` / `AddExpenseViewModel` with store auto-populated from `TitleOrMerchant` + optional *"Use Items Total"* button.
- [ ] Verify existing 0-item SMS approval and manual expense entry behave identically.

### Phase 3 — Analytics Price Tracker Dashboard
- [ ] Add `Spending` | `Price Tracker` segmented toggle to `MonthlySummaryPage` / `MonthlySummaryViewModel`.
- [ ] Display summary stats, search/store filter, and item comparison cards sorted by savings / cheapest store.
- [ ] Add standalone `+ Add / Update Price` modal, plus Edit & Delete actions for existing rows.
- [ ] Add ViewModel tests & update `AppUpdateViewModelTests.cs` constructor calls.

### Phase 4 — Optional Enhancements (Later)
- [ ] **Next-Month Shopping List ("Where to Buy"):** pick items you plan to buy and auto-group them under the cheapest store with estimated total spend.
- [ ] **Store Aliases:** map raw SMS merchant codes (e.g., `RELSMARTBLR`, `BIGBASKET`) to friendly store names automatically.
- [ ] **CSV Export / Backup:** export the price comparison sheet alongside expenses.
- [ ] **Local Web Access UI:** expose `/api/prices` endpoints and a Price Tracker tab in the offline browser UI.

---

## 7. Verification Plan (When Implemented)
1. **Unit & Integration Tests:** `dotnet test tests/Vyaya.Tests/Vyaya.Tests.csproj` (verify all existing 68 tests + new price tracking tests pass).
2. **Android Debug Deploy:** Build & run on connected device; test:
   - Recording `Red Label Tea Powder`, `250 g`, `₹151` from a Reliance Smart Point SMS draft.
   - Recording `Red Label Tea Powder`, `250 g`, `₹147` manually for `BigBasket`.
   - Updating `BigBasket` to `₹145` and confirming `ItemPrices` row count stays **2** (updated in place, not 3).
   - Checking **Analytics → Price Tracker** highlights **BigBasket** as best deal (`Save ₹6`).
3. **Android Release `.aab` Publish:** Confirm R8 obfuscation, trimming, and profiled AOT succeed cleanly.

---

## 8. Open Decisions to Confirm Before Coding

1. **Same store, different pack sizes:**  
   - **Default (per your request):** One row per `(ItemId, StoreId)` — keeps table smallest; entering a new size/price overwrites the old one for that store.  
   - **Alternative:** Unique on `(ItemId, StoreId, Unit, Quantity)` — keeps `250 g` and `1 kg` separately at the same store.
2. **Comparison ranking default:**  
   - Rank stores by **normalized unit price** (`₹/kg`, `₹/L`, `₹/pc`) when units are compatible, falling back to raw price only when units match exactly. Confirm if this works for you.
3. **Store name edits on SMS Review:**  
   - Pre-populate from SMS `MerchantName` and let you rename it (e.g., `RELIANCESMART` → `Reliance Smart Point`) so it links cleanly with manual entries. Should we also update the expense's `MerchantName` or keep them independent?
4. **Standalone price entry:**  
   - Should the Analytics **Price Tracker** tab also include a `+ Add Price` button (so you can record shelf prices while comparing shops without creating an expense)?
