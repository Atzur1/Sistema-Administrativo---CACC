"""Convert a directory of TRX results to a GitLab-compatible JUnit report.

Usage: python .ci/trx_to_junit.py RESULTS_DIRECTORY OUTPUT_XML
Invalid or empty inputs fail closed; diagnostic output never includes test content.
"""

import argparse
from decimal import Decimal, InvalidOperation
from pathlib import Path
import re
import sys
import xml.etree.ElementTree as ET


class InvalidResults(ValueError):
    pass


def duration_seconds(value):
    if not value:
        return Decimal(0)
    match = re.fullmatch(r'(?:(\d+)\.)?(\d+):(\d{2}):(\d{2}(?:\.\d+)?)', value)
    if not match:
        raise InvalidResults('Invalid test duration.')
    days, hours, minutes, seconds = match.groups()
    seconds = Decimal(seconds)
    if int(minutes) >= 60 or seconds >= 60:
        raise InvalidResults('Invalid test duration.')
    return Decimal(int(days or 0) * 86400 + int(hours) * 3600 + int(minutes) * 60) + seconds


def convert(source):
    files = sorted(path for path in source.rglob('*') if path.is_file() and path.suffix.lower() == '.trx')
    if not files:
        raise InvalidResults('No TRX files found.')
    report = ET.Element('testsuites')
    totals = dict(tests=0, failures=0, skipped=0, errors=0)
    total_time = Decimal(0)
    for path in files:
        root = ET.parse(path).getroot()
        # Strip namespace prefixes, retaining the TRX tree structure.
        for node in root.iter():
            node.tag = node.tag.rsplit('}', 1)[-1]
        if root.tag != 'TestRun':
            raise InvalidResults('Invalid TRX root.')
        results = root.findall('./Results/UnitTestResult')
        if not results:
            raise InvalidResults('A TRX file contains no test results.')
        classes = {test.get('id'): test.find('TestMethod').get('className', '')
                   for test in root.findall('./TestDefinitions/UnitTest') if test.find('TestMethod') is not None}
        suite = ET.SubElement(report, 'testsuite', name=path.relative_to(source).as_posix())
        counts = dict(tests=0, failures=0, skipped=0, errors=0)
        elapsed = Decimal(0)
        for result in results:
            outcome = result.get('outcome')
            if outcome not in {'Passed', 'Failed', 'Error', 'Timeout', 'Aborted', 'NotExecuted', 'Inconclusive', 'NotRunnable', 'Disconnected', 'Warning', 'Completed'}:
                raise InvalidResults('Unsupported or missing TRX outcome.')
            name = result.get('testName')
            if not name:
                raise InvalidResults('Missing test name.')
            duration = duration_seconds(result.get('duration'))
            elapsed += duration
            counts['tests'] += 1
            case = ET.SubElement(suite, 'testcase', name=name, classname=classes.get(result.get('testId'), ''), time=str(duration))
            if outcome in {'NotExecuted', 'Inconclusive', 'NotRunnable'}:
                counts['skipped'] += 1
                ET.SubElement(case, 'skipped', message=outcome)
            elif outcome != 'Passed':
                counts['failures'] += 1
                message = result.findtext('./Output/ErrorInfo/Message') or outcome
                stack = result.findtext('./Output/ErrorInfo/StackTrace') or ''
                ET.SubElement(case, 'failure', message=message, type=outcome).text = '\n'.join(filter(None, (message, stack)))
        suite.attrib.update({key: str(value) for key, value in counts.items()})
        suite.set('time', str(elapsed))
        for key in totals:
            totals[key] += counts[key]
        total_time += elapsed
    report.attrib.update({key: str(value) for key, value in totals.items()})
    report.set('time', str(total_time))
    return ET.ElementTree(report)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('input_directory', type=Path)
    parser.add_argument('output_xml', type=Path)
    args = parser.parse_args()
    try:
        if not args.input_directory.is_dir():
            raise InvalidResults('Input directory does not exist.')
        report = convert(args.input_directory)
        args.output_xml.parent.mkdir(parents=True, exist_ok=True)
        report.write(args.output_xml, encoding='utf-8', xml_declaration=True)
    except (OSError, ET.ParseError, InvalidResults, InvalidOperation):
        print('TRX conversion failed: invalid, empty, or unreadable results.', file=sys.stderr)
        return 1
    return 0


if __name__ == '__main__':
    sys.exit(main())
