import importlib.util
from pathlib import Path
import tempfile
import unittest
import xml.etree.ElementTree as ET

spec = importlib.util.spec_from_file_location("evidence", Path(__file__).with_name("verify-release-test-results.py"))
evidence = importlib.util.module_from_spec(spec)
spec.loader.exec_module(evidence)


class EvidenceTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.path = Path(directory.name)

    def write(self, outcomes):
        root = ET.Element("TestRun", xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010")
        defs = ET.SubElement(root, "TestDefinitions")
        results = ET.SubElement(root, "Results")
        for idx, ((class_name, method), outcome) in enumerate(zip(sorted(evidence.REQUIRED), outcomes)):
            key = str(idx)
            ET.SubElement(ET.SubElement(defs, "UnitTest", id=key), "TestMethod", className=class_name, name=method)
            ET.SubElement(results, "UnitTestResult", testId=key, outcome=outcome)
        ET.ElementTree(root).write(self.path / "coverage.trx")

    def test_pass(self):
        self.write(["Passed", "Passed"])
        self.assertEqual(evidence.verify(self.path), 2)

    def test_missing(self):
        self.write(["Passed"])
        with self.assertRaisesRegex(ValueError, "missing"):
            evidence.verify(self.path)

    def test_skipped(self):
        self.write(["Passed", "NotExecuted"])
        with self.assertRaisesRegex(ValueError, "did not pass"):
            evidence.verify(self.path)

    def test_no_report(self):
        with self.assertRaisesRegex(ValueError, "missing"):
            evidence.verify(self.path)


if __name__ == "__main__":
    unittest.main()
