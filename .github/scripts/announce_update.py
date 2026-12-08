"""Tell the running site an update is coming (docs/deploy/graceful-publish.md).

Every open page shows a countdown banner, and the site replies with how many people have it open. If that's above 0
we wait out the warning so they can finish what they're typing. This never fails the deploy: an older build without
the endpoint, or a site that's down, just means no warning.

Proof we're allowed: a random one-time token uploaded over FTPS to the site's content root (never served), then sent
back in a header. The site deletes it once used.

Env: SITE_URL, FTP_SERVER, FTP_USERNAME, FTP_PASSWORD, WARN_SECONDS (default 30)
"""
import ftplib
import os
import secrets
import time
import urllib.error
import urllib.request

TOKEN_FILE = "update-notice.token"


def ftp_connect():
    server = os.environ["FTP_SERVER"].strip()
    if "://" in server:
        server = server.split("://", 1)[1]
    server = server.rstrip("/")
    # Explicit FTPS, like the rest of the deploy: credentials never cross the wire in plain text.
    ftp = ftplib.FTP_TLS(timeout=60)
    ftp.connect(server)
    ftp.login(os.environ["FTP_USERNAME"], os.environ["FTP_PASSWORD"])
    ftp.prot_p()
    return ftp


def ftp_close(ftp):
    try:
        ftp.quit()
    except (OSError, EOFError):
        ftp.close()


def upload_token(token):
    ftp = ftp_connect()
    try:
        # Not storbinary(): the host resets the data connection during the TLS close handshake, failing the call
        # even though the file arrived. Send, close, then check the reply (same as the offline-page upload).
        conn = ftp.transfercmd(f"STOR {TOKEN_FILE}")
        conn.sendall(token.encode())
        conn.close()
        ftp.voidresp()
    finally:
        ftp_close(ftp)


def delete_token():
    try:
        ftp = ftp_connect()
        try:
            ftp.delete(TOKEN_FILE)
        except ftplib.error_perm:
            pass  # the site already used and deleted it
        finally:
            ftp_close(ftp)
    except Exception:
        pass


def main():
    site = os.environ["SITE_URL"].rstrip("/")
    warn = int(os.environ.get("WARN_SECONDS", "30"))
    token = secrets.token_hex(32)

    try:
        upload_token(token)
    except Exception as e:
        print(f"Couldn't upload the update token ({e}); carrying on without a warning.")
        return

    reply = ""
    try:
        req = urllib.request.Request(f"{site}/maintenance/update-notice?seconds={warn}", data=b"", method="POST",
                                     headers={"X-Update-Token": token})
        with urllib.request.urlopen(req, timeout=30) as resp:
            reply = resp.read().decode("utf-8", "replace")
    except (urllib.error.URLError, TimeoutError) as e:
        print(f"No answer from the update notice ({e}); older build or site down. Carrying on.")
    finally:
        delete_token()

    first = reply.strip().splitlines()[0].strip() if reply.strip() else ""
    if not first.isdigit():
        if reply:
            print("Unexpected reply from the update notice; carrying on.")
        return

    connected = int(first)
    print(f"{site}: {connected} connected.")
    if connected > 0:
        print(f"Someone is connected; waiting {warn}s so they can finish.")
        time.sleep(warn)
    else:
        print("Nobody is connected; publishing now.")


if __name__ == "__main__":
    main()
