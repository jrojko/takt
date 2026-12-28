/* Shared command transport for the ExportPilot pages. */
window.sendTaktCommand = async function (commands, revisionField, revision, request, id, args) {
  function read(page, field, max = 0xffffffff) {
    var raw = page.inputs[field];
    var value = Number(raw);
    if (!/^\d+$/.test(raw) || !Number.isInteger(value) || value > max) {
      throw new Error('Invalid mailbox field ' + field);
    }
    return value;
  }

  async function page(pairs) {
    var reply = await request(commands.template, pairs && new URLSearchParams(pairs).toString());
    if (read(reply, revisionField) !== revision) throw new Error('The program revision in the PLC does not match the page.');
    return reply;
  }

  function pause() { return new Promise(resolve => setTimeout(resolve, 30)); }

  if (commands.protocol !== 2 || !commands.mailboxes?.length || args.length > 6) {
    throw new Error('Invalid mailbox protocol.');
  }
  var token = crypto.getRandomValues(new Uint32Array(1))[0] || 1;
  var head = await page();
  for (const fields of commands.mailboxes) {
    if (args.length > fields.args.length) throw new Error('Too many arguments.');
    var boot = read(head, fields.boot);
    var ack = read(head, fields.ack, 65535);
    if (!boot || read(head, fields.owner) || read(head, fields.claim) || read(head, fields.rev) ||
        read(head, fields.cmd, 65535) || read(head, fields.seq, 65535) !== ack) continue;
    head = await page([[fields.claim, token]]);
    var claimDeadline = performance.now() + Math.min(commands.leaseMilliseconds, 1000);
    while (!read(head, fields.owner) && performance.now() < claimDeadline) {
      await pause();
      head = await page();
    }
    if (read(head, fields.owner) !== token || read(head, fields.boot) !== boot) continue;

    var ticket = read(head, fields.ticket);
    var seq = read(head, fields.ack, 65535) % 65535 + 1;
    var pairs = [[fields.epoch, boot], [fields.grant, ticket], [fields.token, token], [fields.rev, revision], [fields.cmd, id]];
    args.forEach((value, i) => pairs.push([fields.args[i], value]));
    pairs.push([fields.seq, seq]);
    try {
      var reply = await page(pairs);
      var deadline = performance.now() + 2000;
      while (read(reply, fields.boot) === boot) {
        if (read(reply, fields.ack, 65535) === seq && read(reply, fields.ackTicket) === ticket &&
            read(reply, fields.ackToken) === token) {
          var result = read(reply, fields.result, 65535);
          if (Object.keys(commands.results).some(name => name !== 'none' && commands.results[name] === result)) return result;
          break;
        }
        if (read(reply, fields.ticket) !== ticket || performance.now() >= deadline) break;
        await pause();
        reply = await page();
      }
    } catch (error) {
      throw new Error('The result of the command is not known. ' + error.message);
    }
    throw new Error('The result of the command is not known.');
  }
  throw new Error('No mailbox is free.');
};
