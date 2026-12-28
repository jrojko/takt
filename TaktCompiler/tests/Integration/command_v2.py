"""Mailbox protocol helpers shared by the simulator checks."""
import secrets
import struct
import time


def identity(read, write, base, web):
    token = secrets.randbelow(0xffffffff) + 1
    if web:
        write("R", base + 28, struct.pack("<I", token))
    end = time.monotonic() + 2
    while True:
        boot, ticket, owner = struct.unpack("<III", read("R", base + 4, 12))
        if boot and (not web or owner == token):
            return boot, ticket, token
        if time.monotonic() > end:
            raise TimeoutError("no grant")
        time.sleep(.025)


def reserve(fields, request):
    token = secrets.randbelow(0xffffffff) + 1
    page = request({fields["claim"]: token})
    end = time.monotonic() + 2
    while int(page[fields["owner"]]) != token:
        if time.monotonic() > end:
            raise TimeoutError("no web grant")
        time.sleep(.025)
        page = request(None)
    return {fields["epoch"]: int(page[fields["boot"]]), fields["grant"]: int(page[fields["ticket"]]),
            fields["token"]: token}


def confirmed(fields, page, grant, seq):
    return int(page[fields["ack"]]) == seq and all(
        int(page[fields[key]]) == grant[fields[value]]
        for key, value in (("boot", "epoch"), ("ackTicket", "grant"), ("ackToken", "token")))
