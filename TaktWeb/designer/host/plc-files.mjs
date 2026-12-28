// Files of a Foxtrot PLC over EPSNET UDP, service 6c 28 as Teco plc.exe uses
// it: open (02), write (05), read (04), close (03), 220 data bytes a frame.
// plc.exe itself splits larger files into several datagrams per exchange and
// fails on Foxtrot 1; here every exchange is one datagram and one reply.

import { createSocket } from "node:dgram";
import { tr } from "../src/i18n.js";

const CHUNK = 220;
const FRAMES = 4;               // frames in one datagram (plc.exe sends 4 as well)
const MAX_FILE = 4 * 1024 * 1024;
const NAME = /^\/\/(?:[A-Z0-9_]{1,8}\/)*[A-Z0-9_]{1,8}\.[A-Z0-9]{1,3}$/;
const STATION = 0, SOURCE = 0x7d;

const u32 = (...values) => {
  const bytes = Buffer.alloc(values.length * 4);
  values.forEach((value, i) => bytes.writeUInt32LE(value, i * 4));
  return bytes;
};
const sum = bytes => bytes.reduce((total, value) => total + value, 0) & 255;

export function frame(data) {
  const payload = Buffer.concat([Buffer.from([STATION, SOURCE, 0x6c, 0x28]), data]);
  return Buffer.concat([Buffer.from([0x68, payload.length, payload.length, 0x68]), payload, Buffer.from([sum(payload), 0x16])]);
}

export function parseReplies(inner, count) {
  const replies = [];
  let offset = 0;
  while (replies.length < count) {
    const size = inner[offset + 1];
    const end = offset + 6 + size;
    if (inner[offset] !== 0x68 || inner[offset + 2] !== size || inner[offset + 3] !== 0x68 || end > inner.length) throw new Error(tr("The PLC rejected the request or gave an invalid answer."));
    const payload = inner.subarray(offset + 4, offset + 4 + size);
    if (inner[end - 1] !== 0x16 || inner[end - 2] !== sum(payload) || payload[0] !== SOURCE || payload[2] !== 8) throw new Error(tr("Invalid response from the PLC."));
    replies.push(payload.subarray(3));
    offset = end;
  }
  return replies;
}

export class PlcFiles {
  constructor(address, { timeout = 3000 } = {}) {
    const [host, port] = address.split(":");
    this.host = host;
    this.port = Number(port ?? 61682);
    this.timeout = timeout;
    this.sequence = Math.floor(Math.random() * 65536);
  }

  async connect() {
    this.socket = createSocket("udp4");
    this.socket.on("error", () => {});
    await new Promise((done, reject) => {
      this.socket.once("error", reject);
      this.socket.connect(this.port, this.host, () => { this.socket.off("error", reject); done(); });
    });
    return this;
  }

  close() {
    this.socket?.close();
    this.socket = null;
  }

  #once(requests) {
    const sequence = this.sequence = (this.sequence + 1) & 65535;
    const inner = Buffer.concat(requests.map(frame));
    const header = Buffer.alloc(6);
    header.writeUInt16LE(sequence, 0);
    header[2] = 2;
    header.writeUInt16BE(inner.length, 4);
    return new Promise((done, reject) => {
      const finish = (action, value) => {
        clearTimeout(timer);
        this.socket.off("message", listen);
        action(value);
      };
      const listen = data => {
        if (data.length < 7 || data.readUInt16LE(0) !== sequence) return;    // a late reply to an earlier request
        try {
          finish(done, parseReplies(data.subarray(6, 6 + data.readUInt16BE(4)), requests.length));
        } catch (error) {
          finish(reject, error);
        }
      };
      const timer = setTimeout(() => finish(reject, Object.assign(new Error(tr("The PLC {0} does not respond.", this.host)), { code: "timeout" })), this.timeout);
      this.socket.on("message", listen);
      this.socket.send(Buffer.concat([header, inner]), error => { if (error) finish(reject, error); });
    });
  }

  // Reads and writes name their offset, so a repeated request is harmless.
  async #exchange(requests, attempts = 3) {
    for (let attempt = 1; ; attempt++) {
      try {
        return await this.#once(requests);
      } catch (error) {
        if (error.code !== "timeout" || attempt >= attempts) throw error;
      }
    }
  }

  async #open(path, mode, size, action) {
    if (!NAME.test(path)) throw new Error(tr("Invalid file name in the PLC: {0}", path));
    const [reply] = await this.#exchange([Buffer.concat([Buffer.from([2, mode]), u32(size), Buffer.from(path + "\0", "ascii")])], 1);
    const status = reply.readInt32LE(0);
    // CP-1000 and CP-1001 answer 5 for a missing file, some firmwares 3.
    if ((status === 3 || status === 5) && mode === 1) return null;
    if (status !== 0) throw new Error(tr("The PLC did not open {0} (status {1}).", path, status));
    const handle = reply.readUInt32LE(4);
    const close = async stamp => {
      const [closed] = await this.#exchange([Buffer.concat([Buffer.from([3, 0]), u32(handle), stamp])], 1);
      if (closed.readInt32LE(0) !== 0) throw new Error(tr("The PLC did not close {0} (status {1}).", path, closed.readInt32LE(0)));
    };
    let result;
    try {
      result = await action(handle, reply.readUInt32LE(8));
    } catch (error) {
      await close(Buffer.alloc(16)).catch(() => {});
      throw error;
    }
    try {
      await close(mode === 1 ? Buffer.alloc(16) : timestamp(new Date()));
    } catch (error) {
      // A refused close keeps the file open and locked until the PLC restarts.
      await close(Buffer.alloc(16)).catch(() => {});
      throw error;
    }
    return result;
  }

  // The whole file, or null when the PLC has none.
  read(path) {
    return this.#open(path, 1, 0, async (handle, size) => {
      if (size > MAX_FILE) throw new Error(tr("{0} is too large.", path));
      const data = Buffer.alloc(size);
      for (let offset = 0; offset < size;) {
        const requests = [];
        for (let at = offset; at < size && requests.length < FRAMES; at += CHUNK) requests.push(Buffer.concat([Buffer.from([4]), u32(handle, at, Math.min(CHUNK, size - at))]));
        for (const reply of await this.#exchange(requests)) {
          const count = reply.length >= 16 ? reply.readUInt32LE(12) : 0;
          if (!count || reply.readInt32LE(0) !== 0 || reply.readUInt32LE(8) !== offset || reply.length < 16 + count) throw new Error(tr("Reading {0} failed at position {1}.", path, offset));
          reply.copy(data, offset, 16, 16 + count);
          offset += count;
        }
      }
      return data;
    });
  }

  async write(path, bytes, progress = () => {}) {
    return this.#open(path, 6, bytes.length, async handle => {
      for (let offset = 0; offset < bytes.length;) {
        const requests = [];
        for (let at = offset; at < bytes.length && requests.length < FRAMES; at += CHUNK) {
          const part = bytes.subarray(at, at + CHUNK);
          requests.push(Buffer.concat([Buffer.from([5]), u32(handle, at, part.length), part]));
        }
        for (const reply of await this.#exchange(requests)) {
          const count = reply.readUInt32LE(12);
          if (reply.readInt32LE(0) !== 0 || reply.readUInt32LE(8) !== offset || count !== Math.min(CHUNK, bytes.length - offset)) throw new Error(tr("Writing {0} failed at position {1}.", path, offset));
          offset += count;
        }
        progress(offset);
      }
    });
  }
}

// Two times of 6 bytes (year since 1900, month, day, hour, minute, second, UTC)
// and 4 zero bytes. The PLC refuses to close the file with an invalid time (25).
function timestamp(now) {
  const time = Buffer.from([now.getUTCFullYear() - 1900, now.getUTCMonth() + 1, now.getUTCDate(), now.getUTCHours(), now.getUTCMinutes(), now.getUTCSeconds()]);
  return Buffer.concat([time, time, Buffer.alloc(4)]);
}
