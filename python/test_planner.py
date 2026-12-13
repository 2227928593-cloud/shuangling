import json
import unittest
from planner import plan_step, retrieve


class PlannerTests(unittest.TestCase):
    def setUp(self):
        self.context = dict(goal="准备学习", step=1, limit=6, tools=["wait"], native=True,
                            catalog="wait", specs=[dict(name="wait", description="等待", example='{"ms":100}')],
                            notes=["准备学习前打开笔记", "购物单：苹果"])

    def test_context(self):
        def reply(request):
            self.assertNotIn("苹果", request["prompt"])
            self.assertIn("打开笔记", request["prompt"])
            self.assertEqual(len(request["functions"]), 3)
            return json.dumps(dict(name="wait", arguments='{"ms":100}'))
        self.assertEqual(plan_step(self.context, reply)["arguments"], {"ms": 100})
        self.assertEqual(retrieve("准备学习", ["音乐清单"]), [])
        self.assertEqual(len(retrieve("学习", ["学习1", "学习2", "学习3"])), 2)

    def test_invalid_calls(self):
        for name, args in [("wait", '{"ms":true}'), ("wait", '{"ms":1,"ms":2}'),
                           ("wait", '{"extra":1}'), ("stop_task", '{"reason":"未找到"}'),
                           ("finish_task", '{}'), ("unknown", '{}')]:
            with self.subTest(name=name, args=args), self.assertRaises((KeyError, ValueError)):
                plan_step(self.context, lambda _: json.dumps(dict(name=name, arguments=args)))

    def test_budget(self):
        self.context["step"] = 6
        with self.assertRaises(ValueError):
            plan_step(self.context, lambda _: '{"name":"wait","arguments":"{}"}')


if __name__ == "__main__":
    unittest.main()
