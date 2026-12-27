"""The server of the MCP tests' fake endpoints."""
import http.server
import ssl
import sys


class FakeHttpsServer(http.server.ThreadingHTTPServer):
    """A client that refuses the endpoint's certificate closes the connection without sending a request, which is what some tests are about: that is
    not printed as a failure of the server. Any other error of a request is."""

    def handle_error(self, request, client_address):
        if not isinstance(sys.exc_info()[1], (ConnectionError, ssl.SSLError)):
            super().handle_error(request, client_address)
