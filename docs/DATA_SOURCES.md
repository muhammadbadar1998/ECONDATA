# Data sources

EconData pulls each metric through one provider adapter. Metrics are declarative in
[`config/metrics.json`](../config/metrics.json); adding an indicator should not need code.
A missing optional key **skips** that source with a warning instead of failing the run.

| Provider | Access | Frequency | Key | Entity resolves from |
| :--- | :--- | :--- | :--- | :--- |
| World Bank WDI (DBnomics) | `WB/WDI` | Annual | none | `country` dimension -> ISO3 |
| World Bank GEP / OECD | DBnomics datasets | Annual | none | `country` dimension -> ISO3 |
| IMF Primary Commodity Prices | DBnomics `IMF/PCPS` | Monthly | none | `COMMODITY` dimension -> `COMM_<CODE>` |
| Eurostat oil stocks | DBnomics `Eurostat/nrg_stk_oilm`, `nrg_stk_oem` | Monthly | none | `geo` dimension -> ISO3 |
| FRED | `api.stlouisfed.org/fred` | Daily | `FRED_API_KEY` | fixed commodity/entity |
| EIA v2 | `api.eia.gov/v2` | Weekly | `EIA_API_KEY` | fixed entity (USA) |
| Trading Economics calendar | `api.tradingeconomics.com` | event feed | `TRADING_ECONOMICS_API_KEY` | `config/calendar.json` name map |

## IMF Primary Commodity Prices (PCPS)

- Dataset: `IMF/PCPS`, filtered to `FREQ=M`, `REF_AREA=W00`, and `UNIT_MEASURE=USD`
  (prices) or `IX` (indices). Filters live in each metric's `dimension_filters`.
- ~110 commodities; the `PCPS` request returns 82 USD series and 110 index series.
- Commodity entities are `COMM_<CODE>` (for example `COMM_PALUM`); aliases map
  `provider=IMF, provider_code=<CODE>`.

## Eurostat oil stocks

| Metric | Dataset | `stk_flow` | `siec` | Unit |
| :--- | :--- | :--- | :--- | :--- |
| `eu_oil_stocks_total` | `nrg_stk_oilm` | `STKCL_NAT` | `O4000` | Thousand tonnes |
| `eu_oil_stocks_crude` | `nrg_stk_oilm` | `STKCL_NAT` | `O4100_TOT` | Thousand tonnes |
| `eu_oil_stocks_products` | `nrg_stk_oilm` | `STKCL_NAT` | `O4600` | Thousand tonnes |
| `eu_oil_stocks_gasoline` | `nrg_stk_oilm` | `STKCL_NAT` | `O4652` | Thousand tonnes |
| `eu_oil_stocks_diesel` | `nrg_stk_oilm` | `STKCL_NAT` | `O4671` | Thousand tonnes |
| `eu_oil_stocks_jet` | `nrg_stk_oilm` | `STKCL_NAT` | `O4661` | Thousand tonnes |
| `eu_oil_emergency_stocks_days` | `nrg_stk_oem` | `STK_EUE_DIR` | — | Days equivalent |

`geo` codes map to ISO3 through Eurostat aliases (`EL` -> `GRC`, `EU27_2020` -> `EUU`).

## FRED benchmarks (daily)

Configured in `config/metrics.json`; each maps to a fixed commodity entity.

| Metric | FRED series | Entity |
| :--- | :--- | :--- |
| `brent_crude_price_daily` | `DCOILBRENTEU` | `COMM_BRENT` |
| `wti_crude_price_daily` | `DCOILWTICO` | `COMM_WTI` |
| `henry_hub_gas_price_daily` | `DHHNGSP` | `COMM_HENRY_HUB` |
| `us_gulf_gasoline_price_daily` | `DGASUSGULF` | `COMM_US_GASOLINE` |
| `ny_heating_oil_price_daily` | `DHOILNYH` | `COMM_US_HEATING_OIL` |
| `gold_price_daily` | `GOLDPMGBD228NLBM` | `COMM_GOLD` |

## EIA inventories (weekly)

| Metric | EIA v2 series | Entity |
| :--- | :--- | :--- |
| `us_crude_oil_stocks` | `PET.WCESTUS1.W` | USA |
| `us_gasoline_stocks` | `PET.WGTSTUS1.W` | USA |
| `us_distillate_stocks` | `PET.WDISTUS1.W` | USA |
| `us_spr_stocks` | `PET.WCSSTUS1.W` | USA |
| `us_cushing_stocks` | `PET.W_EPC0_SAX_YCUOK_MBBL.W` | USA |
| `us_lower48_gas_storage` | `NG.NW2_EPG0_SWO_R48_BCF.W` | USA |

The FRED/EIA series IDs are configured and parser-tested; live keyed extraction is not
verified without keys in this environment.

## Trading Economics calendar

`calendar sync` fetches a rolling window (`lookback_days`/`lookahead_days` in
`config/calendar.json`, overridable with `--from`/`--to`), maps country names to canonical
entity codes, and upserts events by `(source, source_event_id)`. Events live only in SQLite
(`dbe_economic_events`) and are deliberately excluded from the lake tiers.
