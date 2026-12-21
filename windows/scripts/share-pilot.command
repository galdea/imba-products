#!/usr/bin/env python3
"""Temporarily serve only the verified portable pilot on this Mac's private Wi-Fi."""
import hashlib
import ipaddress
import secrets
import subprocess
import time
from http.server import BaseHTTPRequestHandler, HTTPServer
from pathlib import Path


def wifi():
    ports = subprocess.check_output(["/usr/sbin/networksetup", "-listallhardwareports"], text=True)
    for block in ports.split("\n\n"):
        if "Hardware Port: Wi-Fi" in block:
            device = block.split("Device: ")[1].splitlines()[0]
            def option(name):
                return subprocess.check_output(
                    ["/usr/sbin/ipconfig", "getoption", device, name], text=True).strip()
            address = subprocess.check_output(["/usr/sbin/ipconfig", "getifaddr", device], text=True).strip()
            interface = ipaddress.ip_interface(f"{address}/{option('subnet_mask')}")
            if any(interface.network.subnet_of(ipaddress.ip_network(cidr))
                   for cidr in ("10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16")):
                return interface
    raise SystemExit("Conecta el Mac a una red Wi-Fi privada con DHCP.")


def share(folder, interface, seconds=900):
    archive, = folder.glob("Imba-Context-*-pilot-*-win-x64.zip")
    expected = archive.with_suffix(".zip.sha256").read_text().split()[0]
    payload = archive.read_bytes()
    if hashlib.sha256(payload).hexdigest() != expected:
        raise SystemExit("El ZIP cambió. Descarga cancelada.")
    route = "/" + secrets.token_urlsafe(24) + "/" + archive.name

    class Download(BaseHTTPRequestHandler):
        def setup(self):
            self.request.settimeout(10)
            super().setup()

        def log_message(self, *args):
            pass

        def do_HEAD(self):
            if self.path != route or ipaddress.ip_address(self.client_address[0]) not in interface.network:
                self.send_error(404)
                return False
            self.send_response(200)
            self.send_header("Content-Type", "application/zip")
            self.send_header("Content-Length", str(len(payload)))
            self.send_header("Cache-Control", "no-store")
            self.send_header("Content-Disposition", f'attachment; filename="{archive.name}"')
            self.end_headers()
            return True

        def do_GET(self):
            if self.do_HEAD():
                try:
                    self.wfile.write(payload)
                except OSError:
                    return
                self.server.complete = True

    with HTTPServer((str(interface.ip), 0), Download) as server:
        server.complete = False
        server.timeout = 1
        print("Solo en Wi-Fi de confianza. Un ZIP, máximo 15 minutos. Ctrl+C para cerrar.")
        print("Compara este SHA-256 en el PC antes de abrir el ZIP:", expected)
        print(f"http://{interface.ip}:{server.server_port}{route}", flush=True)
        deadline = time.monotonic() + seconds
        while not server.complete and time.monotonic() < deadline:
            server.handle_request()
        print("Servidor cerrado.")


if __name__ == "__main__":
    share(Path(__file__).resolve().parent, wifi())
