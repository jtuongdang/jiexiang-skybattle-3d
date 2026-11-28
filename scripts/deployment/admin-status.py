import datetime as dt
import json
import os
import re
import sys
from urllib import parse, request


def retail_hourly_rate(sku, region):
    override = os.getenv("SKYBATTLE_COMPUTE_USD_PER_HOUR")
    if override is not None:
        return float(override)
    if not re.fullmatch(r"[a-zA-Z0-9_]+", sku) or not re.fullmatch(r"[a-z0-9]+", region):
        raise ValueError("Unexpected Azure VM SKU or region")
    filters = (
        f"serviceName eq 'Virtual Machines' and armSkuName eq '{sku}' "
        f"and armRegionName eq '{region}' and priceType eq 'Consumption'"
    )
    params = parse.urlencode({"api-version": "2023-01-01-preview", "$filter": filters})
    with request.urlopen(f"https://prices.azure.com/api/retail/prices?{params}", timeout=6) as response:
        items = json.load(response)["Items"]
    prices = {
        item["retailPrice"] for item in items
        if item["unitOfMeasure"] == "1 Hour" and item["currencyCode"] == "USD"
        and item["type"] == "Consumption" and item["isPrimaryMeterRegion"]
        and item["productName"].startswith("Virtual Machines ")
        and not any(label in f'{item["productName"]} {item["skuName"]} {item["meterName"]}'.lower()
                    for label in ("windows", "spot", "low priority"))
    }
    if len(prices) != 1:
        raise ValueError("Azure returned no unique Linux retail rate")
    return prices.pop()


def main():
    vm_uptime = int(float(sys.stdin.readline().split()[0]))
    sku, region = sys.stdin.readline().split()
    telemetry = json.load(sys.stdin)
    observed = dt.datetime.fromisoformat(telemetry["observedUtc"].replace("Z", "+00:00"))
    age = (dt.datetime.now(dt.timezone.utc) - observed).total_seconds()
    if not -5 <= age <= 15:
        raise ValueError("Stale server status. Check the systemd service or journal.")

    print(f'Players online: {telemetry["players"]} | Connecting: {telemetry["handshakes"]}')
    print(f'Server uptime: {dt.timedelta(seconds=telemetry["uptimeSeconds"])}')
    print(f'VM uptime since boot: {dt.timedelta(seconds=vm_uptime)}')
    auto_stop = "enabled" if telemetry["idleAutoStopEnabled"] else "disabled"
    if telemetry["shuttingDown"]:
        auto_stop = "deallocation requested"
    print(f'Idle auto-stop: {auto_stop} | Idle: {telemetry["idleSeconds"]} s')
    try:
        rate = retail_hourly_rate(sku, region)
        print(f"Compute estimate since boot: USD {vm_uptime / 3600 * rate:.4f} "
              f"(USD {rate:.5f}/h, {sku}, {region}, before credits)")
    except (OSError, ValueError, KeyError) as error:
        print(f"Compute estimate unavailable: {error}")


if __name__ == "__main__":
    try:
        main()
    except (KeyError, ValueError, IndexError) as error:
        sys.exit(f"Server telemetry unavailable: {error}")
