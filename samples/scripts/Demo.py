"""Shows off Python in SpecOps: typed parameters, output streams, progress, result rows and cancellation.

SpecOps passes the parameters and the run context to the specops module:
params.Name (or params["Name"]), context.user, context.client_ip, context.run_id, context.script_id, context.script_name.
"""

import csv
import logging
import os
import platform
import sys
import time

from specops import context, debug, error, information, params, progress, result, verbose, warning

message = params.Message
count = int(params.get("Count", 3))

information(f"Hello {context.user}! This is run {context.run_id} from {context.client_ip}.")
information(f"Python {platform.python_version()} on {platform.system()} {platform.release()}.")

for i in range(1, count + 1):
    progress("Demo", f"Step {i} of {count}", int(i / count * 100))
    print(f"[{i}/{count}] {message}")
    time.sleep(0.4)

if params.get("When"):
    print(f"When: {params.When:%A, %d %B %Y}")
if params.get("Environment"):
    print(f"Environment: {params.Environment}")

warning("This is a warning.")
verbose("This is verbose output.")
debug("This is debug output.")
logging.basicConfig(level=logging.INFO, format="%(levelname)s %(message)s")
logging.info("stderr (including the logging module) shows as information.")

# Rows for the Results view (sortable, and exportable as CSV or JSON).
result(
    [
        {"Name": "Python", "Value": platform.python_version()},
        {"Name": "Executable", "Value": sys.executable},
        {"Name": "Machine", "Value": platform.machine()},
    ],
    type_name="Environment",
)

# Files written to context.output_dir can be downloaded from the run page.
with open(os.path.join(context.output_dir, "environment.csv"), "w", newline="", encoding="utf-8") as f:
    csv.writer(f).writerows(
        [["Name", "Value"], ["Python", platform.python_version()], ["Machine", platform.machine()]]
    )

if params.get("IncludeErrors"):
    error("A reported error: the script keeps going, and the run finishes as completed with errors.")

delay = int(params.get("DelaySeconds", 5))
information(f"Sleeping {delay} seconds so you can try Cancel...")
time.sleep(delay)
print("Done.")
