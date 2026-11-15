#!/usr/bin/env python3
"""Test FTP/FTPS server (pyftpdlib): ftp_server.py ROOT PORT USER PASSWORD [CERTFILE]
Prints "ready" when listening. With CERTFILE it requires explicit TLS (AUTH TLS)."""
import sys
from pyftpdlib.authorizers import DummyAuthorizer
from pyftpdlib.handlers import FTPHandler
from pyftpdlib.servers import FTPServer

root, port, user, password = sys.argv[1], int(sys.argv[2]), sys.argv[3], sys.argv[4]
authorizer = DummyAuthorizer()
authorizer.add_user(user, password, root, perm="elradfmwMT")
handler = FTPHandler
if len(sys.argv) > 5:
    from pyftpdlib.handlers import TLS_FTPHandler
    handler = TLS_FTPHandler
    handler.certfile = sys.argv[5]
    handler.tls_control_required = True
    handler.tls_data_required = True
handler.authorizer = authorizer
handler.passive_ports = range(port + 1, port + 40)
server = FTPServer(("127.0.0.1", port), handler)
print("ready", flush=True)
server.serve_forever()
