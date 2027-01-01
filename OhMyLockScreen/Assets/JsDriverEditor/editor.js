"use strict";

const bridge = window.chrome.webview;
const reportFailure = () => bridge.postMessage({ kind: "failed" });
const baseUrl = new URL(".", location.href).href;
window.MonacoEnvironment = { baseUrl };
// Monaco 0.55 的中文 AMD 模块名包含 .js 后缀。
require.config({
    baseUrl,
    paths: { vs: baseUrl + "vs" },
    "vs/nls": { availableLanguages: { "*": "zh-cn.js" } }
});

require(["vs/editor/editor.main"], () => {
    const ts = monaco.languages.typescript;
    const defaults = ts.javascriptDefaults;
    defaults.setCompilerOptions({
        target: ts.ScriptTarget.ES2022,
        module: ts.ModuleKind.None,
        lib: ["es2022"],
        allowNonTsExtensions: true,
        allowJs: true,
        checkJs: true,
        noEmit: true,
        strictNullChecks: true
    });
    // TypeScript 遇到顶层 return 会跳过整个返回表达式的语义检查。
    // 保留原文的语法检查与补全，语义检查使用与宿主相同的函数体。
    defaults.setDiagnosticsOptions({ noSemanticValidation: true });

    function checkDriver(source) {
        const body = monaco.editor.createModel("", "plaintext", monaco.Uri.parse("file:///driver-body.js"));
        let timer;

        async function validate() {
            const version = source.getVersionId();
            const current = () => !source.isDisposed() && source.getVersionId() === version;
            const worker = await ts.getJavaScriptWorker();
            if (!current()) return;

            body.setValue(`(() => {\n${source.getValue()}\n})()`);
            const service = await worker(body.uri);
            if (!current()) return;

            const diagnostics = await service.getSemanticDiagnostics(body.uri.toString());
            if (!current()) return;

            const markers = [];
            for (const diagnostic of diagnostics) {
                const start = body.getPositionAt(diagnostic.start);
                const end = body.getPositionAt(diagnostic.start + diagnostic.length);
                if (start.lineNumber <= 1 || start.lineNumber > source.getLineCount() + 1) continue;
                markers.push({
                    startLineNumber: start.lineNumber - 1,
                    startColumn: start.column,
                    endLineNumber: end.lineNumber - 1,
                    endColumn: end.column,
                    severity: diagnostic.category === 1 ? monaco.MarkerSeverity.Error : monaco.MarkerSeverity.Warning,
                    code: String(diagnostic.code),
                    message: diagnostic.messageText.messageText ?? diagnostic.messageText
                });
            }
            monaco.editor.setModelMarkers(source, "driver", markers);
        }

        function schedule() {
            clearTimeout(timer);
            timer = setTimeout(() => validate().catch(error => console.error(error)), 250);
        }

        source.onDidChangeContent(schedule);
        source.onWillDispose(() => {
            clearTimeout(timer);
            body.dispose();
        });
        schedule();
    }

    const editor = monaco.editor.create(document.getElementById("editor"), {
        model: null,
        ariaLabel: "驱动器 JavaScript 脚本",
        automaticLayout: true,
        minimap: { enabled: false },
        lineNumbersMinChars: 3,
        lineDecorationsWidth: 8,
        fontFamily: 'Cascadia Mono, Consolas, "Microsoft YaHei UI", monospace',
        fontSize: 13,
        lineHeight: 20,
        padding: { top: 8, bottom: 8 },
        tabSize: 4,
        scrollBeyondLastLine: false,
        folding: false,
        stickyScroll: { enabled: false },
        links: false,
        wordWrap: "on",
        fixedOverflowWidgets: true
    });

    let revision;
    let model;
    let definitions;
    const send = kind => bridge.postMessage({ kind, revision, script: model.getValue() });

    bridge.addEventListener("message", ({ data }) => {
        if (data.theme) monaco.editor.setTheme(data.theme);
        if (data.kind !== "open") return;
        if (revision !== data.revision) {
            revision = data.revision;
            editor.setModel(null);
            model?.dispose();
            definitions?.dispose();
            definitions = defaults.addExtraLib(data.declarations, "file:///drivers.d.ts");
            model = monaco.editor.createModel(data.script, "javascript", monaco.Uri.parse("file:///driver.js"));
            editor.setModel(model);
            checkDriver(model);
            model.onDidChangeContent(() => send("change"));
        }
        editor.layout();
        if (data.line && model.getValue(monaco.editor.EndOfLinePreference.LF) === data.script.replace(/\r\n?/g, "\n")) {
            const position = model.validatePosition({ lineNumber: data.line, column: data.column ?? 1 });
            editor.setPosition(position);
            editor.revealPositionInCenter(position, monaco.editor.ScrollType.Immediate);
        }
        editor.focus();
    });

    editor.addCommand(monaco.KeyMod.CtrlCmd | monaco.KeyCode.KeyS, () => send("commit"));
    bridge.postMessage({ kind: "ready" });
}, reportFailure);
