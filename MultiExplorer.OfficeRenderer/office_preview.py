# MultiExplorer's independent Office preview driver. CC0-1.0, see LICENSE.txt.
# Runs only against the private bundled LibreOffice engine and temporary snapshots.
import json
import os
from pathlib import Path
import subprocess
import sys
import time
import uuid


PROFILE = '''<?xml version="1.0" encoding="UTF-8"?>
<oor:items xmlns:oor="http://openoffice.org/2001/registry">
  <item oor:path="/org.openoffice.Office.Common/Security/Scripting">
    <prop oor:name="MacroSecurityLevel" oor:op="fuse"><value>3</value></prop>
  </item>
  <item oor:path="/org.openoffice.Setup/L10N">
    <prop oor:name="ooLocale" oor:op="fuse"><value>en-US</value></prop>
  </item>
  <item oor:path="/org.openoffice.Setup/Office">
    <prop oor:name="ooSetupInstCompleted" oor:op="fuse"><value>true</value></prop>
    <prop oor:name="LastCompatibilityCheckID" oor:op="fuse"><value>8221e31b3ac356a1623c672912a3d2b492f7e3d1</value></prop>
  </item>
</oor:items>
'''


def respond(kind, **values):
    print(json.dumps(dict(Type=kind, **values), ensure_ascii=True), flush=True)


def main():
    # The parent assigns this process to its lifetime job before authorizing startup.
    initial = sys.stdin.readline()
    if not initial or json.loads(initial).get('Type') != 'Initialize':
        return
    program, workspace = (Path(value).resolve() for value in sys.argv[1:3])
    native_libraries = os.add_dll_directory(str(program))
    os.environ['URE_BOOTSTRAP'] = 'vnd.sun.star.pathname:' + str(program / 'fundamental.ini')
    sys.path.insert(0, str(program))
    import uno
    from com.sun.star.connection import NoConnectException

    profile = workspace / 'profile'
    (profile / 'user').mkdir(parents=True)
    (profile / 'user' / 'registrymodifications.xcu').write_text(PROFILE, encoding='utf-8')
    extensions = workspace / 'extensions'
    extensions.mkdir()
    pipe = 'MultiExplorer.Office.' + uuid.uuid4().hex
    desktop = None
    server = None
    with (workspace / 'engine.log').open('wb') as engine_log:
        try:
            server = subprocess.Popen([
                str(program / 'soffice.com'), '-env:UserInstallation=' + profile.as_uri(),
                '-env:BUNDLED_EXTENSIONS=' + extensions.as_uri(), '--headless', '--nologo',
                '--nodefault', '--norestore', '--nolockcheck',
                '--accept=pipe,name=' + pipe + ';urp;StarOffice.ComponentContext',
            ], cwd=program, stdin=subprocess.DEVNULL, stdout=engine_log, stderr=engine_log,
                creationflags=subprocess.CREATE_NO_WINDOW)
            local = uno.getComponentContext()
            resolver = local.ServiceManager.createInstanceWithContext('com.sun.star.bridge.UnoUrlResolver', local)
            deadline = time.monotonic() + 40
            while True:
                try:
                    context = resolver.resolve('uno:pipe,name=' + pipe + ';urp;StarOffice.ComponentContext')
                    break
                except NoConnectException:
                    if server.poll() is not None or time.monotonic() >= deadline:
                        raise RuntimeError('The private Office engine did not become ready.')
                    time.sleep(0.05)
            desktop = context.ServiceManager.createInstanceWithContext('com.sun.star.frame.Desktop', context)
            never_execute = uno.getConstantByName('com.sun.star.document.MacroExecMode.NEVER_EXECUTE')
            no_update = uno.getConstantByName('com.sun.star.document.UpdateDocMode.NO_UPDATE')

            def prop(name, value):
                result = uno.createUnoStruct('com.sun.star.beans.PropertyValue')
                result.Name, result.Value = name, value
                return result

            respond('Ready', EngineProcessId=server.pid)
            for line in sys.stdin:
                request = json.loads(line)
                if request.get('Type') == 'Close':
                    break
                if request.get('Type') != 'Render':
                    raise ValueError('Unknown Office preview request.')
                document = None
                try:
                    document = desktop.loadComponentFromURL(Path(request['Input']).as_uri(), '_blank', 0, (
                        prop('Hidden', True), prop('ReadOnly', True),
                        prop('MacroExecutionMode', never_execute), prop('UpdateDocMode', no_update),
                    ))
                    if document is None:
                        raise RuntimeError('The document could not be loaded.')
                    document.storeToURL(Path(request['Output']).as_uri(), (
                        prop('FilterName', request['Filter']), prop('Overwrite', True),
                    ))
                    document.close(True)
                    document = None
                    respond('Rendered')
                except Exception as error:
                    respond('Error', Error=str(error))
                finally:
                    if document is not None:
                        document.dispose()
        finally:
            if desktop is not None:
                desktop.terminate()
            if server is not None:
                try:
                    server.wait(timeout=3)
                except subprocess.TimeoutExpired:
                    server.kill()
                    server.wait(timeout=3)
    native_libraries.close()


if __name__ == '__main__':
    try:
        main()
    except Exception as error:
        respond('Error', Error=str(error))
        sys.exit(1)
