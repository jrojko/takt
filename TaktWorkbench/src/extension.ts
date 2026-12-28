import * as vscode from "vscode";
import { Diagnostics } from "./core/diagnostics";
import { Projects } from "./core/projects";
import { registerSourceFormat } from "./mosaic/sourceFormat";
import { registerStructuredText } from "./st/index";
import { TaktAnalysis } from "./takt/analysis";
import { TaktCompiler } from "./takt/compiler";
import { registerInactiveBranches } from "./takt/inactiveBranches";
import { registerLanguageFeatures } from "./takt/languageFeatures";
import { Workbench } from "./workbench";

export async function activate(context: vscode.ExtensionContext): Promise<void> {
  const output = vscode.window.createOutputChannel("PLC");
  const diagnostics = new Diagnostics();
  const projects = new Projects();
  const compiler = new TaktCompiler(context, projects);
  const analysis = new TaktAnalysis(compiler, projects, diagnostics);
  const workbench = new Workbench(context, projects, compiler, diagnostics, output);
  context.subscriptions.push(output, diagnostics, projects, compiler, analysis, workbench,
    registerInactiveBranches(compiler, projects), registerLanguageFeatures(analysis), registerStructuredText(projects), registerSourceFormat(projects, output));
  await workbench.refresh();
}
