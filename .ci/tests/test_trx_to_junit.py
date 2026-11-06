import subprocess
import sys
import tempfile
import unittest
from pathlib import Path
import xml.etree.ElementTree as ET


SCRIPT = Path(__file__).resolve().parents[1] / 'trx_to_junit.py'


class ConversionTests(unittest.TestCase):
    def run_conversion(self, sources):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            for name, content in sources.items():
                path = root / name
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_text(content, encoding='utf-8')
            output = root / 'report.xml'
            result = subprocess.run([sys.executable, str(SCRIPT), str(root), str(output)], capture_output=True, text=True)
            report = ET.parse(output).getroot() if output.exists() else None
            return result, report

    def test_namespaced_pass_fail_skip_and_details(self):
        result, report = self.run_conversion({'run.trx': '''<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><Results>
          <UnitTestResult testName="passes" outcome="Passed" duration="00:00:01.250" />
          <UnitTestResult testName="fails" outcome="Failed" duration="01:02:03.500"><Output><ErrorInfo><Message>expected &lt; actual</Message><StackTrace>at example</StackTrace></ErrorInfo></Output></UnitTestResult>
          <UnitTestResult testName="skips" outcome="NotExecuted" duration="00:00:00" />
        </Results></TestRun>'''})
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual((report.get('tests'), report.get('failures'), report.get('skipped')), ('3', '1', '1'))
        self.assertAlmostEqual(float(report.get('time')), 3724.75)
        cases = report.findall('./testsuite/testcase')
        self.assertEqual(len(cases), 3)
        self.assertEqual(cases[1].find('failure').get('message'), 'expected < actual')
        self.assertIn('at example', cases[1].find('failure').text)
        self.assertIsNotNone(cases[2].find('skipped'))

    def test_recursive_files_have_distinct_suites_and_preserve_class(self):
        trx = '<TestRun><TestDefinitions><UnitTest id="a"><TestMethod className="Example.Tests" /></UnitTest></TestDefinitions><Results><UnitTestResult testId="a" testName="same" outcome="Passed" duration="00:00:00.5" /></Results></TestRun>'
        result, report = self.run_conversion({'a/run.trx': trx, 'b/run.trx': trx})
        self.assertEqual(result.returncode, 0, result.stderr)
        suites = report.findall('testsuite')
        self.assertEqual(len(suites), 2)
        self.assertNotEqual(suites[0].get('name'), suites[1].get('name'))
        self.assertEqual(report.get('tests'), '2')
        self.assertEqual(suites[0].find('testcase').get('classname'), 'Example.Tests')

    def test_invalid_or_empty_inputs_fail_without_report(self):
        for sources in ({}, {'bad.trx': '<secret'}, {'empty.trx': '<TestRun><Results /></TestRun>'}, {'missing.trx': '<TestRun />'}, {'unknown.trx': '<TestRun><Results><UnitTestResult testName="x" outcome="Mystery" /></Results></TestRun>'}):
            with self.subTest(sources=sources):
                result, report = self.run_conversion(sources)
                self.assertNotEqual(result.returncode, 0)
                self.assertIsNone(report)
                self.assertNotIn('<secret', result.stderr)

    def test_invalid_duration_and_partially_valid_directory_fail_closed(self):
        valid = '<TestRun><Results><UnitTestResult testName="ok" outcome="Passed" /></Results></TestRun>'
        invalid_duration = '<TestRun><Results><UnitTestResult testName="bad" outcome="Passed" duration="00:99:00" /></Results></TestRun>'
        for sources in ({'a.trx': valid, 'b.trx': '<broken'}, {'run.trx': invalid_duration}):
            with self.subTest(sources=sources):
                result, report = self.run_conversion(sources)
                self.assertNotEqual(result.returncode, 0)
                self.assertIsNone(report)


if __name__ == '__main__':
    unittest.main()
