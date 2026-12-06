"""Check C#-rendered specimen/report fixtures without connecting to an HPM database.

Run the LabSpecimenRenderingTests first. Python dependencies: Pillow, zxing-cpp,
playwright. Uses installed Edge on Windows, or PLAYWRIGHT_CHROMIUM_EXECUTABLE.
HPM_SPECIMEN_PYTHON_TOOLS may point to an isolated dependency directory.
Outputs stay in the ignored test bin/specimen-preview directory.
"""
import math
import os
import re
import sys
import threading
import http.server
import xml.etree.ElementTree as ET
from pathlib import Path

if os.environ.get("HPM_SPECIMEN_PYTHON_TOOLS"):
    sys.path.insert(0, os.environ["HPM_SPECIMEN_PYTHON_TOOLS"])
from PIL import Image, ImageDraw
import zxingcpp
from playwright.sync_api import sync_playwright

root = Path(__file__).resolve().parents[1]
folder = root / "HPM.Web.Tests/bin/Debug/net8.0/specimen-preview"
sources = list(folder.glob("*.svg"))
assert len(sources) >= 5, "Run LabSpecimenRenderingTests first."
for source in sources:
    svg = ET.parse(source).getroot()
    width, height = map(float, svg.attrib["viewBox"].split()[2:])
    scale = 4
    image = Image.new("RGB", (math.ceil(width * scale), math.ceil(height * scale)), "white")
    draw = ImageDraw.Draw(image)
    for rect in svg.findall("{http://www.w3.org/2000/svg}rect"):
        if rect.attrib.get("fill") == "#ffffff":
            continue
        x, y = float(rect.attrib.get("x", 0)), float(rect.attrib.get("y", 0))
        w, h = float(rect.attrib["width"]), float(rect.attrib["height"])
        draw.rectangle((int(x * scale), int(y * scale), int((x + w) * scale) - 1, int((y + h) * scale) - 1), fill="black")
    decoded = zxingcpp.read_barcode(image)
    assert decoded and decoded.text == source.stem, (source, decoded)
    print("Decoded Code128:", decoded.text)


class Handler(http.server.SimpleHTTPRequestHandler):
    def __init__(self, *args, **kwargs):
        super().__init__(*args, directory=str(root), **kwargs)

    def log_message(self, *args):
        pass

    def translate_path(self, path):
        if path == "/app.css":
            return str(root / "HPM.Web/wwwroot/app.css")
        return super().translate_path(path)


server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), Handler)
threading.Thread(target=server.serve_forever, daemon=True).start()
try:
    with sync_playwright() as p:
        executable = os.environ.get("PLAYWRIGHT_CHROMIUM_EXECUTABLE")
        if not executable and os.name == "nt":
            executable = str(Path(os.environ["ProgramFiles(x86)"]) / "Microsoft/Edge/Application/msedge.exe")
        browser = p.chromium.launch(executable_path=executable, headless=True)
        base = f"http://127.0.0.1:{server.server_address[1]}"
        for fixture, element, pages in [("department-draft", "department-reports-print", 3), ("department-published-inline", "department-reports-print", 3), ("specimen-label", "unique-tube-label", 1)]:
            page = browser.new_page(viewport={"width": 1280, "height": 1000}, device_scale_factor=2)
            page.goto(base + "/HPM.Web.Tests/bin/Debug/net8.0/specimen-preview/" + fixture + ".html")
            page.screenshot(path=str(folder / (fixture + ".png")), full_page=True)
            page.add_script_tag(url=base + "/HPM.Web/wwwroot/app.js")
            page.evaluate("id => hpm.printElement(id, 'Automated fixture')", element)
            frame = page.locator("iframe").last.element_handle().content_frame()
            frame.evaluate("window.print=()=>{}")
            frame.wait_for_selector("#" + element, state="attached")
            printed = frame.content()
            printpage = browser.new_page(device_scale_factor=3)
            printpage.set_content(printed.replace("<head>", '<head><base href="' + base + '/">'))
            printpage.emulate_media(media="print")
            pdf_path = folder / (fixture + ".pdf")
            printpage.pdf(path=str(pdf_path), prefer_css_page_size=True)
            count = len(re.findall(rb"/Type\s*/Page\b", pdf_path.read_bytes()))
            assert count == pages, (fixture, count)
            if fixture == "specimen-label":
                label = printpage.locator(".lab-unique-tube-label")
                screenshot = folder / "printed-tube-label.png"
                label.screenshot(path=str(screenshot))
                expected = re.search(r"\b[1-9][0-9]{11}\b", label.inner_text()).group(0)
                decoded = zxingcpp.read_barcode(Image.open(screenshot))
                assert decoded and decoded.text == expected, decoded
                print("Actual label print decodes to:", decoded.text)
            print(f"Actual {element} output: {count} PDF page(s).")
        browser.close()
finally:
    server.shutdown()
