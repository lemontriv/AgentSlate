// Independent checks of documented CLI behavior. Each case owns its app, data and TEMP.
import {test} from 'node:test';
import assert from 'node:assert/strict';
import {randomUUID} from 'node:crypto';
import {spawn, spawnSync} from 'node:child_process';
import {basename, dirname, join} from 'node:path';
import {tmpdir} from 'node:os';
import {cpSync, mkdirSync, mkdtempSync, readFileSync, readdirSync, realpathSync, rmSync, writeFileSync} from 'node:fs';

export function parseOutput(command,text) {
  try { return JSON.parse(text); }
  catch { throw Error('Invalid JSON from '+command+' ('+text.length+' characters)'); }
}

export function cleanupIndex(scratch) {
  const parent=join(scratch,'Slate-Edits');
  const folders=readdirSync(parent,{withFileTypes:true}).filter(entry=>entry.isDirectory());
  assert.equal(folders.length,1);
  return join(parent,folders[0].name);
}

export function scenario(name, check) {
  test(name, async t => {
    // Windows runners may expose TEMP through an 8.3 alias while .NET reports the long path.
    const temp=realpathSync.native(tmpdir());
    const root=mkdtempSync(join(temp,'SlateRegression-'));
    t.after(()=>{
      assert.equal(dirname(root),temp);
      assert.ok(basename(root).startsWith('SlateRegression-'));
      rmSync(root,{recursive:true,maxRetries:5,retryDelay:200});
    });
    const client=join(root,'client'), project=join(root,'Git 한글 project'), scratch=join(root,'temp');
    for(const dir of [client,project,scratch]) mkdirSync(dir);
    cpSync(join(import.meta.dirname,'../app'),join(client,'app'),{recursive:true});
    const env={...process.env,TEMP:scratch,TMP:scratch,SLATE_LANG:'en',SLATE_SESSION_ID:randomUUID()};
    for(const key of Object.keys(env)) if(key.startsWith('GIT_')) delete env[key];
    Object.assign(env,{GIT_CONFIG_NOSYSTEM:'1',GIT_CONFIG_GLOBAL:join(root,'no-config'),GIT_TERMINAL_PROMPT:'0'});
    function git(...args) {
      const out=spawnSync('git',['-C',project,...args],{env,encoding:'utf8',windowsHide:true,timeout:15000});
      assert.equal(out.status,0,'Fixture Git failed: '+args[0]+' '+out.stderr);
      return out.stdout.trimEnd();
    }
    git('init','-q','--initial-branch=main');
    git('config','user.name','Test Agent');
    git('config','user.email','test@example.invalid');
    git('config','core.autocrlf','false');
    git('config','core.hooksPath',join(root,'no-hooks'));
    function commit(...files) {
      git('add','--',...files);
      git('commit','-qm','fixture','--',...files);
      return git('rev-parse','HEAD');
    }
    const owner=env.SLATE_SESSION_ID, peer=randomUUID();
    const prefix=[join(client,'app/Slate.dll'),'--cli','--project',project];
    const options={cwd:client,env,windowsHide:true,timeout:30000};
    function execute(args, expected=0, key) {
      const result=spawnSync('dotnet',[...prefix,...args],{
        ...options,encoding:'utf8',input:key ? key+'\n' : ''
      });
      if(result.error) throw result.error;
      assert.equal(result.status,expected,'Unexpected exit for '+args[0]+' '+args[1]+' '+result.stderr.slice(0,350));
      return {text:result.stdout.trim(),error:result.stderr.trim()};
    }
    const run=(...args)=>execute(...args).text;
    function parallelResult(args,key) {
      return new Promise((resolve,reject)=>{
        const child=spawn('dotnet',[...prefix,'--error-json',...args],options);
        let output='',error='';
        child.stdout.setEncoding('utf8').on('data',chunk=>output+=chunk);
        child.stderr.setEncoding('utf8').on('data',chunk=>error+=chunk);
        child.on('error',reject);
        child.stdin.on('error',reject);
        child.on('close',status=>resolve({status,output,error}));
        child.stdin.end(key ? key+'\n' : '');
      });
    }
    const attempt=async (args,key)=>(await parallelResult(args,key)).status;
    const cli=(...args)=>parseOutput(args[0],run(args));
    const reject=(...args)=>run(args,1);
    const path=file=>join(project,file);
    const put=(file,data)=>{mkdirSync(dirname(path(file)),{recursive:true});writeFileSync(path(file),data);};
    const read=file=>readFileSync(path(file),'utf8');
    const prepare=file=>cli('optimistic','prepare',file);
    const apply=(file,copy)=>cli('optimistic','apply',file,'--from',copy.prepared);
    const {repo}=cli('register',project);
    assert.equal(dirname(repo),join(client,'data','git'));
    await check({git,commit,execute,project,cli,run,attempt,parallelResult,reject,put,read,path,prepare,apply,repo,scratch,client,env,owner,peer});
  });
}

