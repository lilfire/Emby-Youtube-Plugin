"""Bind observed runtime pins to each specific reviewed assembly and signature."""
import json
import pathlib

def verify_contracts(audit):
    if not __debug__:
        raise RuntimeError('Verification requires Python assertions.')
    assert audit['AssemblyPinsMatched'] and audit['AllAliasesMatched'] and audit['ExpectedMethods'] == audit['FoundMethods'] == 73
    assert len(audit['Methods']) == 73 and all(row['Found'] and row['Matched']
        and row['ActualSHA256'] == row['ExpectedActualSHA256']
        and row['CanonicalSHA256'] == row['ExpectedCanonicalSHA256'] for row in audit['Methods'])
    reference = json.loads((pathlib.Path(__file__).resolve().parents[3] / 'Contracts' / 'Emby-4.10.0.40-linux.json').read_text(encoding='utf-8'))
    contracts = {row['Assembly']+'|'+row['Method']: row for row in reference['Contracts']
        if row['BaselineSHA256'] != row['CandidateSHA256']}
    assert {row['Signature'] for row in audit['Methods']} == contracts.keys()
    assert audit['Assemblies'] == {name: reference['CandidateAssemblySHA256'][name]
        for name in {row['Assembly'] for row in contracts.values()}}
    for row in audit['Methods']:
        contract = contracts[row['Signature']]
        assert row['ActualSHA256'] == contract['CandidateSHA256'] and row['CanonicalSHA256'] == contract['BaselineSHA256']
