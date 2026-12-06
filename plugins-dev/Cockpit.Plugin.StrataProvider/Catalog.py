"""Read Strata's shipped catalog and fit rules without downloading or starting a model."""
import json
import os
import sys
from contextlib import redirect_stdout

terminal, settings_json = sys.argv[1:]
sys.path.insert(0, terminal)
from strata_cli.launch.catalog import Catalog, SYSTEM_ROOM_GB
from strata_control import engine_component

settings = json.loads(settings_json)
with redirect_stdout(sys.stderr):
    catalog = Catalog(src=terminal, root=os.environ["STRATA_INSTALL_DIR"])
    hardware = catalog.hardware()
    backend = catalog.installed_backend() or engine_component.detect_backend()[0]
    gpus = [g for g in hardware.get("gpus", []) if g.get("usable", True)]
    if backend == "hip" and catalog.installed_backend() == "hip":
        setup = catalog.strata.setup_module()
        engine = engine_component.resolve(backend="hip")
        hip = setup.hip_devices(engine.root / "strata-device.exe") or []
        if hip:
            gpus = [g for g in gpus if g.get("vendor") != "amd"] + [g for g in hip if not setup.amd_problem(g)]
    name = settings.get("Device")
    matching = [g for g in gpus if g.get("name") == name]
    if name and len(matching) != 1:
        raise ValueError(f"Strata could not resolve the selected device: {name}")
    ram = hardware.get("ram_gb") or 0
    cores = (hardware.get("cpu") or {}).get("cores") or 0
    usable_ram = max(0, ram - settings["RamReserveGiB"])
    threads = max(0, cores - settings["CoreReserve"])
    considered = matching or gpus
    fit_hardware = dict(hardware)
    fit_hardware["ram_gb"] = max(0, usable_ram + SYSTEM_ROOM_GB)
    fit_hardware["gpus"] = [
        dict(g, vram_gb=max(0, (g.get("vram_gb") or 0) - settings["VramReserveMiB"] / 1024))
        for g in considered
    ]
    rows = catalog.rows(fit_hardware)
    suggested_context = catalog.recommendation(fit_hardware).get("context") or 65536

response = {
    "Backend": backend,
    "RamGiB": ram,
    "Cores": cores,
    "Threads": threads,
    "SuggestedContext": suggested_context,
    "Devices": [
        {"Name": g.get("name"), "Index": g.get("index"), "VramGiB": g.get("vram_gb"),
         "Vendor": g.get("vendor"), "NativeHip": g.get("driver") == "hip"}
        for g in gpus if g.get("name") and g.get("index") is not None
    ],
    "Models": [
        {
            "Id": row.id, "Family": row.family, "Variant": row.model, "Title": row.title,
            "DownloadGiB": row.download_gb, "VramGiB": row.need_vram_gb,
            "RamGiB": row.need_ram_gb, "SpillGiB": row.spill_gb,
            "Installed": row.installed, "Update": bool(row.update), "Recommended": row.recommended and threads > 0 and row.spill_gb == 0,
            "Verdict": "no" if threads == 0 or usable_ram == 0 or row.verdict == "disk" else
                "tight" if row.spill_gb > 0 else row.verdict,
            "Reason": "No CPU cores remain within the reserve." if threads == 0 else
                "No RAM remains within the reserve." if usable_ram == 0 else
                "Weights spill to disk within the selected reserves." if row.spill_gb > 0 else row.words,
        }
        for row in rows if row.offered and not row.custom
    ],
}
print(json.dumps(response, allow_nan=False))
