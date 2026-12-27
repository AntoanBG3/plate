"""
Runs inside the container that export.py starts: opens the .docx in LibreOffice, fills in the table of contents, saves the
PDF and prints the lines of the table of contents as JSON, so that export.py can write them in the .docx too.

Usage: python3 word_to_pdf.py <absolute path of the .docx> <absolute path of the .pdf>
"""

import json
import subprocess
import sys
import time

import uno
from com.sun.star.beans import PropertyValue
from com.sun.star.connection import NoConnectException


def option(name, value):
    result = PropertyValue()
    result.Name, result.Value = name, value
    return result


def connect():
    context = uno.getComponentContext()
    resolver = context.ServiceManager.createInstanceWithContext("com.sun.star.bridge.UnoUrlResolver", context)
    for _ in range(120):
        try:
            remote = resolver.resolve("uno:pipe,name=note;urp;StarOffice.ComponentContext")
            return remote.ServiceManager.createInstanceWithContext("com.sun.star.frame.Desktop", remote)
        except NoConnectException:
            time.sleep(0.5)
    raise SystemExit("LibreOffice did not start")


docx, pdf = sys.argv[1:]
office = subprocess.Popen(
    ["soffice", "-env:UserInstallation=file:///tmp/profile", "--headless", "--norestore", "--accept=pipe,name=note;urp;"],
    stdout=subprocess.DEVNULL,
)
desktop = connect()
document = desktop.loadComponentFromURL(f"file://{docx}", "_blank", 0, (option("Hidden", True),))
if document is None:
    raise SystemExit(f"LibreOffice could not open {docx}")
contents = document.getDocumentIndexes().getByIndex(0)
contents.update()
document.storeToURL(f"file://{pdf}", (option("FilterName", "writer_pdf_Export"),))
print(json.dumps(contents.getAnchor().getString().splitlines()))
document.close(True)
desktop.terminate()
office.wait(30)
