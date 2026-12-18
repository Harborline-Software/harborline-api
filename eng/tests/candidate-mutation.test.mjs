import {test} from 'node:test'
import assert from 'node:assert/strict'
import {createHash} from 'node:crypto'
import {inputs,effective,validateReport,tool,strykerStartupArguments,strykerPin,pinnedStrykerVersion,strykerPackageHashes,requireRootToolManifest,startReviewedStryker,validateStrykerHelp} from '../candidate-mutation.mjs'
// Pinned Stryker5 primary source: --version supplies ProjectVersionInput;
// --help is covered by ShouldNotStartStryker_WithHelpArgument. The package
// identity comes from the independent literal tool manifest, not a help banner.
test('Stryker startup uses local inventory and non-mutating help, never bare --version',()=>{
  assert.deepEqual(strykerStartupArguments(),{inventory:['tool','list','--local'],help:['tool','run','dotnet-stryker','--','--help']})
})
// T-1342 acceptance 2 literals (version 5.2.0, command dotnet-stryker), not the manifest under test.
const reviewedPin={version:'5.2.0',commands:['dotnet-stryker'],rollForward:false,
  packageSha256:'a5085504e781020f9f9096321c4d79aed586714bef4df7879526df90f07846b2'}
test('local restored Stryker package requires exact version and command',()=>{
  const row='dotnet-stryker\t5.2.0\tdotnet-stryker'
  const listing=`Package Id      Version      Commands          Manifest\r\n--------\r\n${row}  /repo/.config/dotnet-tools.json\r\n`
  assert.equal(pinnedStrykerVersion(listing,reviewedPin),'5.2.0')
  for(const bad of ['','other-tool\t5.2.0\tdotnet-stryker','dotnet-stryker\t5.0.0\tdotnet-stryker',
    'dotnet-stryker\t15.2.0\tdotnet-stryker','dotnet-stryker\t5.2.0.1\tdotnet-stryker','dotnet-stryker\t5.2.0\tother-command',
    'dotnet-stryker\t5.2.0',row+'\n'+row]) {
    assert.throws(()=>pinnedStrykerVersion(bad,reviewedPin),/mismatch/)
  }
})
test('reviewed Stryker manifest requires an exact release, package digest and local command',()=>{
  const exact={version:'8.1.3',commands:['dotnet-stryker'],rollForward:false,packageSha256:'a'.repeat(64)}
  const manifest=entry=>({version:1,isRoot:true,tools:{'dotnet-stryker':entry}})
  assert.equal(strykerPin(manifest(exact)).version,'8.1.3')
  for(const changed of [{version:'8.*'},{version:null},{commands:['other']},{commands:['dotnet-stryker','dotnet-stryker']},
    {rollForward:true},{packageSha256:undefined},{packageSha256:'too-short'}]) {
    assert.throws(()=>strykerPin(manifest({...exact,...changed})),/Invalid reviewed/)
  }
  assert.throws(()=>strykerPin({...manifest(exact),isRoot:false}),/Invalid reviewed/)
  assert.throws(()=>strykerPin({...manifest(exact),version:2}),/Invalid reviewed/)
})
test('Stryker command lookup requires the same root manifest from the project directory',()=>{
  const root=mkdtempSync(path.join(os.tmpdir(),'stryker-manifest-'))
  const project=path.join('project','tests')
  try {
    mkdirSync(path.join(root,'.config'))
    const manifest=readFileSync(new URL('../../.config/dotnet-tools.json',import.meta.url))
    writeFileSync(path.join(root,'.config','dotnet-tools.json'),manifest)
    const digest=createHash('sha256').update(manifest).digest('hex')
    requireRootToolManifest(root,project,digest)
    assert.throws(()=>requireRootToolManifest(root,'.','0'.repeat(64)),/Root tool manifest changed/)
    // Each manifest the SDK would find first from the Stryker working directory (both file
    // names, in the directory itself, a parent, and a bare one at the root) is refused.
    for(const shadow of [['project','tests','dotnet-tools.json'],['project','tests','.config','dotnet-tools.json'],
      ['project','dotnet-tools.json'],['project','.config','dotnet-tools.json'],['dotnet-tools.json']]) {
      mkdirSync(path.join(root,...shadow.slice(0,-1)),{recursive:true})
      writeFileSync(path.join(root,...shadow),manifest)
      assert.throws(()=>requireRootToolManifest(root,project,digest),/Unexpected local tool manifest/,shadow.join('/'))
      rmSync(path.join(root,...shadow))
    }
    requireRootToolManifest(root,project,digest)
  } finally {rmSync(root,{recursive:true,force:true})}
})
test('Stryker package receipt hashes every file in the exact version and checks the archive digest',()=>{
  const cache=mkdtempSync(path.join(os.tmpdir(),'stryker-pin-'))
  const pin={version:'8.1.3',packageSha256:'ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad'}
  const directory=path.join('dotnet-stryker',pin.version)
  const archive=path.join(directory,'dotnet-stryker.8.1.3.nupkg')
  const companion=path.join(directory,'tools','fixture.txt')
  try {
    mkdirSync(path.join(cache,directory,'tools'),{recursive:true})
    mkdirSync(path.join(cache,'dotnet-stryker','8.1.30'),{recursive:true})
    writeFileSync(path.join(cache,'dotnet-stryker','8.1.30','other.txt'),'ignored')
    writeFileSync(path.join(cache,companion),'')
    assert.throws(()=>strykerPackageHashes(cache,pin),/package absent or SHA-256 mismatch/)
    writeFileSync(path.join(cache,archive),'abc')
    assert.deepEqual(strykerPackageHashes(cache,pin),{
      [archive]:pin.packageSha256,
      [companion]:'e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855'
    })
    writeFileSync(path.join(cache,archive),'abd')
    assert.throws(()=>strykerPackageHashes(cache,pin),/SHA-256 mismatch/)
  } finally {rmSync(cache,{recursive:true,force:true})}
})
// T-1342 reviewed pin. Oracle: T-1342's record (acceptance 2), confirmed by sha256sum of
// the official nuget.org archive api.nuget.org/v3-flatcontainer/dotnet-stryker/5.2.0/
// dotnet-stryker.5.2.0.nupkg (45404069 bytes, downloaded independently 2026-12-17).
// The inventory row is literal `dotnet tool list --local` output from SDK 11.0.100.
test('root tool manifest pins the reviewed dotnet-stryker 5.2.0 archive digest',()=>{
  const manifest=JSON.parse(readFileSync(new URL('../../.config/dotnet-tools.json',import.meta.url)))
  assert.deepEqual(manifest,{version:1,isRoot:true,tools:{'dotnet-stryker':reviewedPin}})
  const listing='Package Id          Version      Commands            Manifest\n'+
    '--------------------------------------------------------------------------------------------------------\n'+
    'dotnet-stryker      5.2.0        dotnet-stryker      /home/user/harborline-api/.config/dotnet-tools.json\n'
  assert.equal(pinnedStrykerVersion(listing,strykerPin(manifest)),'5.2.0')
})
test('reviewed archive digest is checked before Stryker first starts, and the mutation starts only after it',()=>{
  const root=mkdtempSync(path.join(os.tmpdir(),'stryker-order-'))
  const controller=path.join(root,'controller'),candidate=path.join(root,'candidate'),cache=path.join(root,'nuget')
  const testDir=path.join('apps','host','tests')
  // Literal pin; the digest is SHA-256("abc"), FIPS 180-2 appendix B.1.
  const reviewed=JSON.stringify({version:1,isRoot:true,tools:{'dotnet-stryker':{version:'8.1.3',
    packageSha256:'ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad',commands:['dotnet-stryker'],rollForward:false}}})
  const head='c'.repeat(40)
  const controllerManifest=path.join(controller,'.config','dotnet-tools.json')
  const archive=path.join(cache,'dotnet-stryker','8.1.3','dotnet-stryker.8.1.3.nupkg')
  let calls,listing,runs=0,output
  const record=(exe,args,cwd)=>calls.push([exe,...args,'@'+path.relative(root,cwd)].join(' '))
  const checked=(exe,args,cwd)=>{
    record(exe,args,cwd)
    if(exe==='git')return reviewed
    if(args[1]==='list')return listing
    if(args[1]==='run')return 'Stryker: Stryker mutator for .Net\n  --config-file <path>'
    return ''
  }
  const run=(exe,args,cwd)=>{record(exe,args,cwd);return {status:0,signal:null}}
  const start=()=>{
    calls=[];output=path.join(root,'out'+(runs++));mkdirSync(output)
    const receipt={controllerHead:head,operationalHashes:{'.config/dotnet-tools.json':{controller:createHash('sha256').update(reviewed).digest('hex')}}}
    const started=startReviewedStryker(checked,run,receipt,{controller,candidate,testDir,cache,config:{mutate:['A.cs']},output})
    return {receipt,started}
  }
  const show=`git show ${head}:.config/dotnet-tools.json @controller`
  const restore=`dotnet tool restore --tool-manifest ${controllerManifest} @controller`
  const inventory='dotnet tool list --local @controller'
  const help='dotnet tool run dotnet-stryker -- --help @controller'
  const reset=()=>{
    for(const checkout of [controller,candidate]) {
      rmSync(checkout,{recursive:true,force:true})
      mkdirSync(path.join(checkout,'.config'),{recursive:true})
      writeFileSync(path.join(checkout,'.config','dotnet-tools.json'),reviewed)
    }
    writeFileSync(archive,'abc')
    listing='dotnet-stryker 8.1.3 dotnet-stryker'
  }
  try {
    mkdirSync(path.dirname(archive),{recursive:true})
    reset()
    const {receipt,started}=start()
    const config=path.join(output,'effective-config.json'),raw=path.join(output,'raw')
    assert.deepEqual(calls,[show,restore,inventory,help,
      `dotnet tool run dotnet-stryker -- --config-file ${config} --output ${raw} @${path.join('candidate',testDir)}`])
    assert.deepEqual(started,{raw,result:{status:0,signal:null}})
    assert.equal(readFileSync(config,'utf8'),'{\n  "stryker-config": {\n    "mutate": [\n      "A.cs"\n    ]\n  }\n}')
    assert.equal(receipt.toolVersion,'8.1.3')
    assert.equal(receipt.toolPackageHashes[path.join('dotnet-stryker','8.1.3','dotnet-stryker.8.1.3.nupkg')],
      'ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad')
    // Literal; review note 4: `dotnet tool list --local` reads the manifest, the digest binds the bytes.
    assert.deepEqual(receipt.toolIdentity,{packageId:'dotnet-stryker',version:'8.1.3',
      versionEvidence:'local tool manifest inventory; restored archive bound by reviewed SHA-256',
      startupEvidence:'help only; no project analysis or mutation'})
    // Each refusal stops before any tool start, writes no effective config and never starts the mutation.
    const refused=(pattern,expectedCalls)=>{
      assert.throws(start,pattern)
      assert.deepEqual(calls,expectedCalls)
      assert.equal(existsSync(path.join(output,'effective-config.json')),false)
      reset()
    }
    writeFileSync(archive,'abd')
    refused(/SHA-256 mismatch/,[show,restore,inventory])
    listing='dotnet-stryker 8.1.4 dotnet-stryker'
    refused(/version\/command mismatch/,[show,restore,inventory])
    writeFileSync(path.join(candidate,'.config','dotnet-tools.json'),reviewed.replace('8.1.3','8.1.4'))
    refused(/Root tool manifest changed/,[show])
    writeFileSync(controllerManifest,reviewed.replace('8.1.3','8.1.4'))
    refused(/Root tool manifest changed/,[show])
    mkdirSync(path.join(candidate,testDir,'.config'),{recursive:true})
    writeFileSync(path.join(candidate,testDir,'.config','dotnet-tools.json'),reviewed)
    refused(/Unexpected local tool manifest/,[show])
  } finally {rmSync(root,{recursive:true,force:true})}
})
test('startup help requires the pinned CLI identity and actual config option',()=>{
  assert.doesNotThrow(()=>validateStrykerHelp('Stryker: Stryker mutator for .Net\nOptions:\n  --config-file <relative-path>'))
  for(const bad of ['', 'Missing value for option \'version\'', 'Version: 5.0.0', 'Other tool --config-file', 'Stryker: Stryker mutator for .Net'])assert.throws(()=>validateStrykerHelp(bad))
})
// Independent literals from the approved T-1005 preset contract, also exposed by
// candidate-mutation.yml. Never import the controller's project/filter as an oracle.
const expectedProject='apps/local-node-host/tests/tests.csproj'
const expectedFormsFilter='FullyQualifiedName~FormDefinitionRouteTests|FullyQualifiedName~RoleGateAdmissionTests.AdmissionMatrix_UsesAuthorityDerivedOwnerAndRefusesBeforeStore'
const required=['Health/A.cs','Health/B.cs']
const report=()=>({schemaVersion:'2',files:Object.fromEntries(required.map(f=>[f,{source:'literal\n',mutants:[{id:'1',status:'Killed',killedBy:['t1']}]}])),testFiles:{'tests.cs':{tests:[{id:'t1',name:'Actual route test'}]}}})
const source=()=> 'literal\n', exit={status:0,signal:null}
test('exact inputs reject traversal and unlisted presets',()=>{for(const preset of ['forms-authoring-files','tenancy-identity-tenant-full'])assert.deepEqual(inputs('a'.repeat(40),expectedProject,preset),{sha:'a'.repeat(40),project:expectedProject,preset});for(const args of [['main',expectedProject,'forms-authoring-files'],['a'.repeat(40),'../tests.csproj','forms-authoring-files'],['a'.repeat(40),expectedProject,'whole']])assert.throws(()=>inputs(...args))})
test('fixed Forms config and tenancy first-match exclusions',()=>{const def={slices:[{name:'earlier',include:['**/Authoriz*.cs']},{name:'scope-tenancy-identity-tenant',include:['Data/*Tenant*.cs']}]};const base={project:'Harborline.LocalNodeHost.csproj'};const forms=effective('forms-authoring-files',base,def);assert.equal(forms['test-case-filter'],expectedFormsFilter);assert.deepEqual(forms.mutate,['**/Health/FormDefinitionRoutes.cs','**/Health/FormsAuthoringC3Wire.cs']);assert.equal(forms.thresholds.break,0);const tenancy=effective('tenancy-identity-tenant-full',base,def);assert.deepEqual(tenancy.mutate,['Data/*Tenant*.cs','!**/Authoriz*.cs']);assert.equal(tenancy['test-case-filter'],undefined)})
test('valid JSON cannot rescue nonzero/signal/spawn error',()=>{for(const bad of [{status:1},{status:null,signal:'SIGTERM'},{status:0,error:'spawn'}])assert.throws(()=>validateReport(report(),required,source,bad))})
test('requires both units, actual tested mutants and exact source',()=>{const missing=report();delete missing.files[required[1]];assert.throws(()=>validateReport(missing,required,source,exit));const zero=report();zero.files[required[1]].mutants[0].status='Ignored';assert.throws(()=>validateReport(zero,required,source,exit));assert.throws(()=>validateReport(report(),required,()=> 'other',exit))})
test('invalid or absent killed-test IDs fail; Timeout is separate, no named claim',()=>{for(const ids of [[],['missing']]){const r=report();r.files[required[0]].mutants[0].killedBy=ids;assert.throws(()=>validateReport(r,required,source,exit))}const r=report();r.files[required[0]].mutants[0].status='Timeout';const result=validateReport(r,required,source,exit);assert.equal(result.joins.length,1);assert.equal(result.summary.counts.Timeout,1);assert.equal(result.qualificationClaimed,false);assert.equal(result.namedControls,'pending-independent-review')})

test('real harmless fake tool emits JSON and raw exit1 remains rejected',()=>{const result=tool(process.execPath,['-e','console.log('+JSON.stringify(JSON.stringify({'files':{}}))+');process.exitCode=1'],{encoding:'utf8'});assert.deepEqual(JSON.parse(result.stdout),{files:{}});assert.equal(result.status,1);assert.throws(()=>validateReport(report(),required,source,result))})

// Independent literal policy and corruption controls; no SDK, build, mutation or lease.
import {baselineBinding,buildEnvironment,snapshot,assertSnapshot,deterministicZip} from '../candidate-mutation.mjs'
import {existsSync,mkdirSync,mkdtempSync,writeFileSync,readFileSync,utimesSync,rmSync,symlinkSync} from 'node:fs'
import os from 'node:os'
import path from 'node:path'
// First three lines from retained full Forms report c706fc2d3533c5372b256ef6d6aad6345ea5dc5e35e0bd6ac3eeaf42500280f0.
// Original Git blob 0f999c4c4184291c72e9b48f74a99ed8bb752ec0 has exactly one leading UTF-8 BOM.
const retainedFormsPrefix='using System.Text;\nusing System.Text.Json;\nusing System.Text.Json.Serialization;\n'
test('retained full Forms report may omit one original leading BOM without rewriting either source',()=>{for(const [embedded,original] of [[retainedFormsPrefix,'\uFEFF'+retainedFormsPrefix],[retainedFormsPrefix,'\uFEFF'+retainedFormsPrefix.replaceAll('\n','\r\n')],['\uFEFF'+retainedFormsPrefix,'\uFEFF'+retainedFormsPrefix]]){const r=report();r.files[required[0]].source=embedded;const result=validateReport(r,required,file=>file===required[0]?original:source(file),exit);assert.equal(result.joins.length,2);assert.equal(result.qualificationClaimed,false);assert.equal(r.files[required[0]].source,embedded);assert.equal(original.charCodeAt(0),0xFEFF)}})
test('BOM representation mapping rejects content edits trimming internal BOM changes and invented or over-stripped BOMs',()=>{for(const [embedded,original] of [[retainedFormsPrefix.replace('System.Text;','System.IO;'),'\uFEFF'+retainedFormsPrefix],[retainedFormsPrefix.trimEnd(),'\uFEFF'+retainedFormsPrefix],[' '+retainedFormsPrefix,'\uFEFF'+retainedFormsPrefix],[retainedFormsPrefix,' '+retainedFormsPrefix],[retainedFormsPrefix,'\uFEFF\uFEFF'+retainedFormsPrefix],['\uFEFF'+retainedFormsPrefix,retainedFormsPrefix],[retainedFormsPrefix,'\uFEFF'+retainedFormsPrefix.replace('Text.Json;','Text.\uFEFFJson;')],[retainedFormsPrefix.replace('Text.Json;','Text.\uFEFFJson;'),'\uFEFF'+retainedFormsPrefix]]){const r=report();r.files[required[0]].source=embedded;assert.throws(()=>validateReport(r,required,file=>file===required[0]?original:source(file),exit),/Embedded source mismatch/);assert.equal(r.files[required[0]].source,embedded)}})
const row={score:60.23,break:60,tested:1139,killed:778,timeout:2,survived:359,noCoverage:156,measured:'2026-10-05',commit:'560dfc26',tool:'dotnet-stryker 5.0.0',run:'node eng/mutation-report.mjs --full --only apps/local-node-host/tests/tests.csproj --slice scope-tenancy-identity-tenant (winbox, 109 min); T-1005'}
test('only literal reviewed tenancy row changes; other policy or lower floor rejects',()=>{const a={note:'unchanged',slices:{'scope-tenancy-identity-tenant':{status:'pending'},other:{break:80}}};const b=structuredClone(a);b.slices['scope-tenancy-identity-tenant']=row;assert.equal(baselineBinding(JSON.stringify(a),JSON.stringify(b),'tenancy-identity-tenant-full'),'exact-reviewed372-row-only-fixed-floor60');assert.throws(()=>baselineBinding(JSON.stringify(a),JSON.stringify(b),'forms-authoring-files'));for(const mutate of [x=>x.slices.other.break=0,x=>x.slices['scope-tenancy-identity-tenant'].break=59,x=>x.note='changed']){const bad=structuredClone(b);mutate(bad);assert.throws(()=>baselineBinding(JSON.stringify(a),JSON.stringify(bad),'tenancy-identity-tenant-full'))}})
test('NoCoverage-only intended unit rejects and Timeout remains a tested non-kill',()=>{const r=report();r.files[required[1]].mutants=[{status:'NoCoverage'}];assert.throws(()=>validateReport(r,required,source,exit));r.files[required[1]].mutants=[{status:'Timeout'}];assert.equal(validateReport(r,required,source,exit).joins.length,1)})
test('tenancy inherited test filter cannot survive effective config',()=>assert.throws(()=>effective('tenancy-identity-tenant-full',{project:'Harborline.LocalNodeHost.csproj','test-case-filter':'narrow'},{slices:[{name:'scope-tenancy-identity-tenant',include:['**']}] })))
test('scrub removes broker/credential/GH/cache/startup authority and records only approved env',()=>{const env=buildEnvironment({PATH:'/usr/bin',DOTNET_ROOT:'/usr/share/dotnet',ACTIONS_RUNTIME_TOKEN:'secret',GITHUB_TOKEN:'secret',GH_TOKEN:'secret',GITHUB_ENV:'/authority',ACTIONS_CACHE_URL:'authority',NODE_OPTIONS:'--require attacker',DOTNET_STARTUP_HOOKS:'attacker',NUGET_PACKAGES:'/shared',HOME:'/credential-home',GIT_CONFIG_COUNT:'1'},'/isolated');assert.equal(env.HOME,process.platform==='win32'?'\\isolated\\home':'/isolated/home');assert.equal(env.NUGET_PACKAGES,process.platform==='win32'?'\\isolated\\nuget':'/isolated/nuget');assert.equal(env.DOTNET_ROOT,'/usr/share/dotnet');for(const key of ['ACTIONS_RUNTIME_TOKEN','GITHUB_TOKEN','GH_TOKEN','GITHUB_ENV','ACTIONS_CACHE_URL','NODE_OPTIONS','DOTNET_STARTUP_HOOKS','GIT_CONFIG_COUNT'])assert.equal(env[key],undefined)})
test('scrub retains literal controller four GiB and one processor limits while removing hostile overrides',()=>{const env=buildEnvironment({PATH:'/usr/bin',DOTNET_GCHeapHardLimit:'0x100000000',DOTNET_PROCESSOR_COUNT:'1',DOTNET_GCHeapHardLimitPercent:'99',COMPlus_GCHeapHardLimit:'0x200000000',COMPlus_ProcessorCount:'8',NODE_OPTIONS:'--require attacker',DOTNET_STARTUP_HOOKS:'attacker'},'/isolated');assert.equal(env.DOTNET_GCHeapHardLimit,'0x100000000');assert.equal(env.DOTNET_PROCESSOR_COUNT,'1');for(const key of ['DOTNET_GCHeapHardLimitPercent','COMPlus_GCHeapHardLimit','COMPlus_ProcessorCount','NODE_OPTIONS','DOTNET_STARTUP_HOOKS'])assert.equal(env[key],undefined)})
test('scrub refuses malformed disabled or unapproved inherited heap limits',()=>{for(const value of ['', '0', '0x0', '0x200000000', '0x80000000', '4294967296', '0x100000000 ', '--require attacker'])assert.throws(()=>buildEnvironment({PATH:'/usr/bin',DOTNET_GCHeapHardLimit:value},'/isolated'),/Unapproved child resource limit: DOTNET_GCHeapHardLimit/);assert.equal(buildEnvironment({PATH:'/usr/bin'},'/isolated').DOTNET_GCHeapHardLimit,undefined)})
test('scrub refuses malformed disabled or unapproved inherited processor limits',()=>{for(const value of ['', '0', '2', '-1', '1.0', ' 1', 'unlimited'])assert.throws(()=>buildEnvironment({PATH:'/usr/bin',DOTNET_PROCESSOR_COUNT:value},'/isolated'),/Unapproved child resource limit: DOTNET_PROCESSOR_COUNT/);assert.equal(buildEnvironment({PATH:'/usr/bin'},'/isolated').DOTNET_PROCESSOR_COUNT,undefined)})
test('staged changes, identical identity content drift, and changed HEAD/tree reject',()=>{const dir=mkdtempSync(path.join(os.tmpdir(),'candidate-mutation-snapshot-'));try{writeFileSync(path.join(dir,'source.cs'),'initial literal');const original=snapshot(dir,['source.cs']);const identity={head:'a',tree:'b',expectedHead:'a',expectedTree:'b'};assert.doesNotThrow(()=>assertSnapshot(original,snapshot(dir,['source.cs']),identity,''));assert.throws(()=>assertSnapshot(original,original,identity,'M  source.cs'));writeFileSync(path.join(dir,'source.cs'),'changed staged or unstaged');assert.throws(()=>assertSnapshot(original,snapshot(dir,['source.cs']),identity,''));assert.throws(()=>assertSnapshot(original,original,{...identity,head:'new'},''));assert.throws(()=>assertSnapshot(original,original,{...identity,tree:'new'},''))}finally{rmSync(dir,{recursive:true,force:true})}})
test('ZIP identical bytes despite reversed enumeration and changed filesystem mtime',()=>{const dir=mkdtempSync(path.join(os.tmpdir(),'candidate-mutation-zip-'));try{for(const name of ['b.txt','a.txt'])writeFileSync(path.join(dir,name),name);const entries=()=>['b.txt','a.txt'].map(name=>[name,readFileSync(path.join(dir,name))]);const a=deterministicZip(entries());utimesSync(path.join(dir,'a.txt'),new Date(12345),new Date(67890));const b=deterministicZip(entries().reverse());assert.deepEqual(a,b);assert.equal(a.readUInt32LE(0),0x04034b50);assert.equal(a.readUInt16LE(12),33);assert.throws(()=>deterministicZip([['../escape',Buffer.from('x')]]))}finally{rmSync(dir,{recursive:true,force:true})}})
test('score retains exact numerator denominator and existing rounded policy separately',()=>{const r=report();r.files[required[0]].mutants=[{status:'Timeout'},{status:'Survived'},{status:'NoCoverage'}];const result=validateReport(r,required,source,exit);assert.equal(result.scoreArithmetic.numerator,2);assert.equal(result.scoreArithmetic.denominator,4);assert.equal(result.scoreArithmetic.unroundedPercent,50);assert.equal(result.summary.score,50);assert.equal(result.summary.tested,3)})

test('literal official schema2 terminal inventory rejects missing/wrong schema and mixed pending statuses',()=>{for(const version of [undefined,2,'99']){const r=report();r.schemaVersion=version;assert.throws(()=>validateReport(r,required,source,exit))}for(const status of ['NotRun','Pending','unknown',undefined]){const r=report();r.files[required[0]].mutants.push({status});assert.throws(()=>validateReport(r,required,source,exit));const outside=report();outside.files['Outside.cs']={mutants:[{status}]};assert.throws(()=>validateReport(outside,required,source,exit))}const r=report();r.files[required[0]].mutants.push(...['Timeout','Survived','NoCoverage','CompileError','Ignored'].map(status=>({status})));const result=validateReport(r,required,source,exit);assert.equal(result.summary.counts.Killed,2);for(const status of ['Timeout','Survived','NoCoverage','CompileError','Ignored'])assert.equal(result.summary.counts[status],1);assert.equal(result.summary.tested,4)})

test('linked-path CLI reaches actual main and refuses invalid candidate input',()=>{const scratch=mkdtempSync(path.join(os.tmpdir(),'candidate-mutation-entry-'));try{const root=path.resolve(import.meta.dirname,'../..'),link=path.join(scratch,'repo-link');symlinkSync(root,link,process.platform==='win32'?'junction':'dir');const result=tool(process.execPath,[path.join(link,'eng/candidate-mutation.mjs')],{encoding:'utf8',env:buildEnvironment(process.env,path.join(scratch,'isolated'))});assert.notEqual(result.status,0);assert.match(result.stderr,/Invalid candidate\/project\/preset/)}finally{rmSync(scratch,{recursive:true,force:true})}})
