"""Time a shared MC68040 guest image through QEMU's local GDB stub."""
import socket
import struct
import subprocess
import time


def _read(stream, count):
    data = stream.read(count)
    if len(data) != count:
        raise RuntimeError("QEMU GDB stub disconnected")
    return data


def _command(sock, stream, command):
    payload = command.encode("ascii")
    sock.sendall(b"$" + payload + f"#{sum(payload) & 255:02x}".encode("ascii"))
    if _read(stream, 2) != b"+$":
        raise RuntimeError(f"QEMU GDB stub rejected {command}")
    reply = bytearray()
    while (value := _read(stream, 1)) != b"#":
        reply.extend(value)
    if sum(reply) & 255 != int(_read(stream, 2), 16):
        raise RuntimeError("QEMU GDB reply checksum mismatch")
    sock.sendall(b"+")
    return reply.decode("ascii")


def _connect(child, port):
    deadline = time.monotonic() + 10
    while child.poll() is None and time.monotonic() < deadline:
        try:
            return socket.create_connection(("127.0.0.1", port), timeout=0.25)
        except (ConnectionRefusedError, TimeoutError):
            time.sleep(0.01)
    raise RuntimeError("QEMU did not open its local GDB stub")


def sample(executable, image):
    entry = 0x1000
    end = entry + image.stat().st_size - 2
    with socket.socket() as locator:
        locator.bind(("127.0.0.1", 0))
        port = locator.getsockname()[1]
    with subprocess.Popen([
        executable, "-M", "virt", "-cpu", "m68040", "-accel", "tcg",
        "-m", "1M", "-nodefaults", "-display", "none", "-serial", "none",
        "-monitor", "none", "-S", "-gdb", f"tcp:127.0.0.1:{port}",
        "-device", f"loader,file={image},addr={entry:#x},cpu-num=0,force-raw=on",
    ]) as child:
        try:
            with _connect(child, port) as sock, sock.makefile("rb") as stream:
                sock.settimeout(30)
                sock.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
                if _command(sock, stream, f"Z1,{end:x},2") != "OK":
                    raise RuntimeError("QEMU GDB stub refused the stop address")
                for _ in range(2):
                    if _command(sock, stream, f"P11={entry:08x}") != "OK":
                        raise RuntimeError("Could not reset the MC68040 program counter")
                    start = time.perf_counter()
                    stop = _command(sock, stream, "c")
                    elapsed = time.perf_counter() - start
                    if not stop.startswith(("S05", "T05")):
                        raise RuntimeError(f"QEMU did not reach the breakpoint ({stop})")
                registers = struct.unpack_from(">18I", bytes.fromhex(_command(sock, stream, "g")))
                memory = int(_command(sock, stream, "m80000,4"), 16)
                return elapsed, registers[17], registers[0], registers[1], memory
        finally:
            child.terminate()
